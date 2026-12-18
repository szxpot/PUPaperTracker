using System.Text;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;
using UglyToad.PdfPig;

namespace PUPaperTracker.Services;

// Saves proposal documents and extracts text for both PDFs and DOCX files.
public class PdfTextService
{
    private readonly IWebHostEnvironment _env;

    public PdfTextService(IWebHostEnvironment env) => _env = env;

    // Extracts text for the standalone Checker without keeping the upload in the proposal file store.
    // The caller owns validation of the 20 MB limit and accepted extensions.
    public async Task<string> ExtractForCheckAsync(IFormFile file)
    {
        var extension = Path.GetExtension(file.FileName);
        string text;

        if (extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase))
        {
            var temporaryPath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.pdf");
            try
            {
                await using (var output = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    await file.CopyToAsync(output);

                var builder = new StringBuilder();
                using (var pdf = PdfDocument.Open(temporaryPath))
                {
                    foreach (var page in pdf.GetPages())
                        builder.Append(page.Text).Append(' ');
                }
                text = builder.ToString();
            }
            catch (InvalidDataException)
            {
                throw;
            }
            catch
            {
                throw new InvalidDataException("The file could not be read. Make sure it is a valid, text-based PDF.");
            }
            finally
            {
                if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
            }
        }
        else if (extension.Equals(".docx", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                await using var input = file.OpenReadStream();
                using var archive = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: false);
                var document = archive.GetEntry("word/document.xml")
                    ?? throw new InvalidDataException("The DOCX file does not contain a readable document.");
                if (document.Length > 50 * 1024 * 1024)
                    throw new InvalidDataException("The DOCX document contents are too large to process.");

                await using var documentStream = document.Open();
                using var reader = XmlReader.Create(documentStream, new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null,
                    MaxCharactersInDocument = 50 * 1024 * 1024
                });
                var xml = XDocument.Load(reader);
                text = string.Join(" ", xml.Descendants()
                    .Where(element => element.Name.LocalName == "t")
                    .Select(element => element.Value));
            }
            catch (InvalidDataException)
            {
                throw;
            }
            catch
            {
                throw new InvalidDataException("The file could not be read. Make sure it is a valid DOCX document.");
            }
        }
        else
        {
            throw new InvalidDataException("Upload a PDF or DOCX file.");
        }

        if (text.Trim().Length < 50)
            throw new InvalidDataException("No readable text was found. Scanned/image-only PDFs and empty documents are not supported.");

        return text;
    }

    public async Task<(string FileName, string Text)> SaveAndExtractAsync(IFormFile file)
    {
        var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (extension != ".pdf" && extension != ".docx")
            throw new InvalidDataException("Upload a PDF or DOCX file.");

        var folder = Path.Combine(_env.WebRootPath, "uploads");
        Directory.CreateDirectory(folder);

        var storedName = $"{Guid.NewGuid()}{extension}";
        var path = Path.Combine(folder, storedName);

        await using (var stream = new FileStream(path, FileMode.Create))
        {
            await file.CopyToAsync(stream);
        }

        try
        {
            var text = await ExtractForCheckAsync(file);
            return (storedName, text);
        }
        catch (Exception ex)
        {
            File.Delete(path);
            if (ex is InvalidDataException) throw;
            throw new InvalidDataException("The file could not be read. Make sure it is a valid, text-based PDF or DOCX document.");
        }
    }

    public void Delete(string storedName)
    {
        if (string.IsNullOrEmpty(storedName)) return;   // sample entries have no file
        var path = Path.Combine(_env.WebRootPath, "uploads", storedName);
        if (File.Exists(path)) File.Delete(path);
    }
}
