using doc_reader.Application.Models;
namespace doc_reader.Application.Contracts;

public interface IAuditFailureWriter
{
    Task WriteAsync(Guid? actorId, string requestId, CancellationToken token);
}
