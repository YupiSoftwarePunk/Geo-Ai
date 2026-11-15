using doc_reader.Application.Contracts;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.Configuration;
using doc_reader.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;

namespace doc_reader.Infrastructure.Hosting;

// A request lease is the authority for liveness; elapsed time is not evidence
// that another instance has stopped generating. Never invoke inference here.
public sealed class MessageRequestRecoveryWorker(IServiceScopeFactory scopes, BackendOptions options,
    ILogger<MessageRequestRecoveryWorker> logger) : BackgroundService
{
    private int offset;

    public async Task RecoverBatchAsync(CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ChatDbContext>();
        var store = scope.ServiceProvider.GetRequiredService<IMessageRequestStore>();
        var batch = await (from request in db.Set<ChatMessageRequest>().AsNoTracking()
                           join chat in db.Chats.AsNoTracking() on request.ChatId equals chat.Id
                           where request.Status == MessageRequestStatus.Pending && chat.UserId != null
                           orderby request.CreatedAtUtc, request.ChatId, request.Key
                           select new { request.ChatId, request.Key, Owner = chat.UserId!.Value })
            .Skip(offset).Take(options.Pagination.DefaultPageSize).ToArrayAsync(token);
        if (batch.Length == 0) { offset = 0; return; }
        offset = offset <= int.MaxValue - batch.Length ? offset + batch.Length : 0;
        foreach (var item in batch)
        {
            token.ThrowIfCancellationRequested();
            await using var lease = await store.TryAcquireAsync(item.ChatId, item.Key, token);
            if (lease is null) continue;
            var current = await store.FindAsync(item.Owner, item.ChatId, item.Key, token);
            if (current is null || current.Status != MessageRequestStatus.Pending) continue;
            if (current.AssistantMessageId is long messageId &&
                await store.FindMessageAsync(item.Owner, item.ChatId, messageId, token) is { Role: ChatMessageRole.Assistant, Status: ChatMessageStatus.Completed })
                await store.CompleteAsync(item.Owner, item.ChatId, item.Key, messageId, null, token);
            else
                await store.InterruptAsync(item.Owner, item.ChatId, item.Key, token);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try { await RecoverBatchAsync(token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            catch (Exception error) { logger.LogError("Message request recovery failed with {ExceptionType}.", error.GetType().Name); }
            try { await Task.Delay(options.DocumentWorkerPollInterval, token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
        }
    }
}
