using System.Collections.Concurrent;
using Ibr.Application.Mail;

namespace Ibr.Tests.Web;

public sealed class RecordingMailService : IMailService
{
    public ConcurrentQueue<MailRequest> Sent { get; } = new();
    public MailRequest? Last => Sent.LastOrDefault();

    public Task SendAsync(MailRequest request, CancellationToken cancellationToken = default)
    {
        Sent.Enqueue(request);
        return Task.CompletedTask;
    }
}
