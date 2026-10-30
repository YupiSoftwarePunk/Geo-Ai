using System.Globalization;
using System.Text;
using doc_reader.Api.Controllers;
using doc_reader.Application.Models;

namespace doc_reader.Api.Serialization;

public sealed class AgentChatExportWriter(LinkGenerator routes)
{
    public byte[] Write(HttpContext context, AgentChatExport export)
    {
        var text = new StringBuilder();
        text.AppendLine(export.Chat.Title);
        text.AppendLine($"Диалог: {export.Chat.Id}; агент: {export.Chat.AgentId}");
        foreach (var message in export.Messages)
        {
            text.AppendLine();
            text.AppendLine($"[{message.Id.ToString(CultureInfo.InvariantCulture)}] {message.Role} {message.CreatedAtUtc.ToString("O", CultureInfo.InvariantCulture)} ({message.Status})");
            text.AppendLine(message.Content);
            if (message.Error is not null) text.AppendLine(message.Error);
            foreach (var link in message.DocumentLinks)
            {
                var path = routes.GetPathByAction(context, nameof(DocumentsController.Download), "Documents", new { documentId = link.DocumentId })
                    ?? throw new InvalidOperationException("The document download route is not registered.");
                text.AppendLine($"Документ: {link.FileName} [{link.DocumentId}] {path}");
            }
        }
        return Encoding.UTF8.GetBytes(text.ToString());
    }
}
