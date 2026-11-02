using doc_reader.Domain.Entities;

namespace doc_reader.Application.Models;

public sealed record MessageRequestReservation(ChatMessageRequest Request, bool IsNew);
