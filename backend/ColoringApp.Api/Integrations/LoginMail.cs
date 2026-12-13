using System.Net.Mail;

namespace ColoringApp.Api.Integrations;

internal interface ILoginMail
{
    Task SendCodeAsync(string email, string code, CancellationToken cancellationToken);
}

internal sealed class LoginMail(IConfiguration configuration) : ILoginMail
{
    public async Task SendCodeAsync(string email, string code, CancellationToken cancellationToken)
    {
        using var client = new SmtpClient(configuration["Mail:Host"] ?? "127.0.0.1",
            configuration.GetValue("Mail:Port", 1025));
        using var message = new MailMessage(configuration["Mail:Sender"] ?? "coloringapp@local.test", email)
        {
            Subject = "Kod logowania do ColoringApp",
            Body = $"Twój kod logowania: {code}\n\nKod jest ważny przez 10 minut."
        };
        await client.SendMailAsync(message, cancellationToken);
    }
}
