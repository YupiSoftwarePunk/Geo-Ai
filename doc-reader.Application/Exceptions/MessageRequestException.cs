using doc_reader.Domain.Entities;

namespace doc_reader.Application.Exceptions;

public sealed class MessageRequestException(MessageRequestFailure failure) : Exception("The message request has a stored outcome or conflicts with an existing request.")
{
    public MessageRequestFailure Failure { get; } = failure;
}
