using System.Globalization;
using System.Text;
using doc_reader.Api.Controllers;
using doc_reader.Application.Models;
using doc_reader.Application.Options;
using doc_reader.Application.Exceptions;

namespace doc_reader.Api.Serialization;

public sealed class AgentChatExportWriter(LinkGenerator routes, ChatExportLimits limits)
{
    public byte[] Write(HttpContext context, AgentChatExport export)
    {
        if (limits.MaxUtf8Bytes is not > 0) throw new FeatureNotConfiguredException();
        var text = new StringBuilder();
        long bytes = 0;
        void Line(string value)
        {
            bytes += (long)Encoding.UTF8.GetByteCount(value) + Encoding.UTF8.GetByteCount(Environment.NewLine);
            if (bytes > limits.MaxUtf8Bytes.Value) throw new ChatExportTooLargeException();
            text.AppendLine(value);
        }
        Line(export.Chat.Title);
        Line($"Диалог: {export.Chat.Id}; агент: {export.Chat.AgentId}");
        foreach (var message in export.Messages)
        {
            // Check before appending potentially large message content.
            if ((long)text.Length + message.Content.Length + (message.Error?.Length ?? 0) > limits.MaxUtf8Bytes.Value)
                throw new ChatExportTooLargeException();
            Line("");
            Line($"[{message.Id.ToString(CultureInfo.InvariantCulture)}] {message.Role} {message.CreatedAtUtc.ToString("O", CultureInfo.InvariantCulture)} ({message.Status})");
            Line(message.Content);
            if (message.Error is not null) Line(message.Error);
            foreach (var link in message.DocumentLinks)
            {
                var path = routes.GetPathByAction(context, nameof(DocumentsController.Download), "Documents", new { documentId = link.DocumentId })
                    ?? throw new InvalidOperationException("The document download route is not registered.");
                Line($"Документ: {link.FileName} [{link.DocumentId}] {path}");
            }
        }
        return Encoding.UTF8.GetBytes(text.ToString());
    }
}
