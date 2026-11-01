namespace doc_reader.Application.DTO.Accounts;

public sealed record CsrfTokenResponse(string? Token)
{
    public override string ToString() => "CsrfTokenResponse { Token = [redacted] }";
}
