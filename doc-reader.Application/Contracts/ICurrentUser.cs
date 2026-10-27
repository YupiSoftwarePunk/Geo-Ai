namespace doc_reader.Application.Contracts;

public interface ICurrentUser
{
    Guid UserId { get; }
    Guid SessionId { get; }
}
