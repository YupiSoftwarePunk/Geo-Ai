using doc_reader.Application.Models;
namespace doc_reader.Application.Contracts;

public interface IAuditFailureBuffer
{
    bool TryEnqueue(AuditFailureEntry entry);
    void Acknowledge(Guid id);
    long RejectedCount { get; }
}
