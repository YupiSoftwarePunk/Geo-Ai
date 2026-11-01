namespace doc_reader.Application.Models;

public sealed record DocumentFileSnapshot(byte[] Content, string ContentHash, string FileName);
