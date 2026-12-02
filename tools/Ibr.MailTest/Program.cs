using System.Diagnostics;
using Ibr.Application.Mail;
using Ibr.Infrastructure.Mail;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

// Mismo UserSecretsId que src/Ibr.Web: la herramienta reutiliza los secretos ya configurados.
string[] defaultRecipients =
[
    "fabrizio.diaz@ibr.com.pe",
    "leedryk@gmail.com"
];

var recipients = args.Length > 0 ? args : defaultRecipients;

var configuration = new ConfigurationBuilder()
    .SetBasePath(AppContext.BaseDirectory)
    .AddJsonFile("appsettings.json", optional: true)
    .AddUserSecrets(System.Reflection.Assembly.GetExecutingAssembly(), optional: true)
    .AddEnvironmentVariables()
    .Build();

var services = new ServiceCollection();
services.AddLogging(builder => builder
    .SetMinimumLevel(LogLevel.Information)
    .AddSimpleConsole(options =>
    {
        options.SingleLine = true;
        options.TimestampFormat = "HH:mm:ss ";
    }));
services.AddMailInfrastructure(configuration);

await using var provider = services.BuildServiceProvider();
var mail = provider.GetRequiredService<IMailService>();

const string body = """
    <div style="font-family: Segoe UI, Arial, sans-serif; color: #1f2937;">
      <h2 style="color: #0f4c81;">Prueba Portal IBR</h2>
      <p>Este es un correo de prueba enviado con Microsoft Graph desde el Portal IBR.</p>
      <p>Si lo recibes, el envío automático está operativo.</p>
    </div>
    """;

var stopwatch = Stopwatch.StartNew();

try
{
    await mail.SendAsync(new MailRequest(recipients, "Prueba Portal IBR", body, IsHtml: true));
    stopwatch.Stop();

    Console.WriteLine("HTTP 202 Accepted");
    Console.WriteLine($"Destinatarios: {string.Join(", ", recipients)}");
    Console.WriteLine($"Duración: {stopwatch.ElapsedMilliseconds} ms");
    return 0;
}
catch (MailDeliveryException exception)
{
    stopwatch.Stop();
    Console.WriteLine("ERROR: MailDeliveryException");
    Console.WriteLine($"HTTP: {exception.StatusCode}");
    Console.WriteLine($"Detalle: {exception.Message}");
    return 1;
}
catch (MailAuthenticationException exception)
{
    stopwatch.Stop();
    Console.WriteLine("ERROR: MailAuthenticationException");
    Console.WriteLine("HTTP: 401 (o fallo al obtener token)");
    Console.WriteLine($"Detalle: {exception.Message}");
    return 1;
}
catch (MailConfigurationException exception)
{
    stopwatch.Stop();
    Console.WriteLine("ERROR: MailConfigurationException");
    Console.WriteLine("HTTP: no aplica (configuración incompleta)");
    Console.WriteLine($"Detalle: {exception.Message}");
    return 1;
}
