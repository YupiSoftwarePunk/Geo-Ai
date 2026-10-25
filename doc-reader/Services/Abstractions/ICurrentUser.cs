namespace doc_reader.Services.Abstractions;

public interface ICurrentUser
{
    Guid UserId { get; }
    Guid SessionId { get; }
}
