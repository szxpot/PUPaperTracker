using System.Net;
using System.Net.Mail;

namespace PUPaperTracker.Services;

// Sends emails (password reset links) through the SMTP server set in appsettings.json ("Smtp" section)
public class EmailService
{
    private readonly IConfiguration _config;
    private readonly ILogger<EmailService> _logger;

    public EmailService(IConfiguration config, ILogger<EmailService> logger)
    {
        _config = config;
        _logger = logger;
    }

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(_config["Smtp:Host"]) && !string.IsNullOrWhiteSpace(_config["Smtp:From"]);

    public async Task<bool> SendAsync(string to, string subject, string body)
    {
        if (!IsConfigured) return false;

        try
        {
            using var message = new MailMessage(_config["Smtp:From"]!, to, subject, body);
            using var client = new SmtpClient(_config["Smtp:Host"], _config.GetValue("Smtp:Port", 587))
            {
                EnableSsl = _config.GetValue("Smtp:EnableSsl", true)
            };

            var user = _config["Smtp:User"];
            if (!string.IsNullOrWhiteSpace(user))
                client.Credentials = new NetworkCredential(user, _config["Smtp:Password"]);

            await client.SendMailAsync(message);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not send an email to {To}", to);
            return false;
        }
    }
}
