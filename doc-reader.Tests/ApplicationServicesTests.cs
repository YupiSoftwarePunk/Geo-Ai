using doc_reader.Application.DTO.Pagination;
using doc_reader.Application.DTO.Chats;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Options;
using doc_reader.Domain.Entities;
using doc_reader.Application.Models;
using doc_reader.Application.Services;
using doc_reader.Application.Contracts;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace doc_reader.Tests;

public sealed class ApplicationServicesTests
{
    [Fact]
    public async Task ModelOnlyQueryDoesNotReadDocuments()
    {
        var documents = new FakeDocuments();
        var generator = new FakeGenerator();
        var result = await new QueryService(generator, documents, new State(), new AllowGenerationAccess(), new ImmediateInferenceExecutor(), inputLimits: TestPromptLimits.Default).QueryAsync("hello", false, default);
        Assert.Equal("answer", result.Answer);
        Assert.False(result.UsedDocuments);
        Assert.Empty(result.Sources);
        Assert.Equal(0, documents.Loads);
        Assert.Equal(1, generator.Calls);
    }

    [Fact]
    public async Task DocumentQueryUsesLoadedCorpusAndReportsSources()
    {
        var documents = new FakeDocuments { Documents = [new("a.txt", "content"), new("b.txt", "more")] };
        var generator = new FakeGenerator();
        var result = await new QueryService(generator, documents, new State(), new AllowGenerationAccess(), new ImmediateInferenceExecutor(), inputLimits: TestPromptLimits.Default).QueryAsync("hello", true, default);
        Assert.True(result.UsedDocuments);
        Assert.Equal(2, result.DocumentsSearched);
        Assert.Equal(new[] { "a.txt", "b.txt" }, result.Sources);
        Assert.Same(documents.Documents, generator.Documents);
    }

    [Fact]
    public async Task EmptyLibraryIsRejectedBeforeCallingGenerator()
    {
        var generator = new FakeGenerator();
        await Assert.ThrowsAsync<NoReadableDocumentsException>(() => new QueryService(generator, new FakeDocuments(), new State(), new AllowGenerationAccess(), new ImmediateInferenceExecutor(), inputLimits: TestPromptLimits.Default).QueryAsync("hello", true, default));
        Assert.Equal(0, generator.Calls);
    }

    [Fact]
    public async Task ForeignChatCannotBeReadWrittenOrDeleted()
    {
        var state = new State();
        var chat = new Chat { UserId = Guid.NewGuid() };
        state.Chats.Add(chat);
        var generator = new FakeGenerator();
        var service = ChatService(state, generator);
        Assert.Null(await service.GetChatAsync(chat.Id, default));
        Assert.Null(await service.GetMessagesAsync(chat.Id, new MessagePageRequest { Limit = 50 }, default));
        Assert.Null(await service.SendMessageAsync(chat.Id, "hello", false, null, default));
        Assert.False(await service.DeleteAsync(chat.Id, default));
        Assert.Empty(state.Messages);
        Assert.Equal(0, generator.Calls);
    }

    [Fact]
    public async Task ChatPersistsCompletedAnswerAndNormalizesFirstTitle()
    {
        var state = new State();
        var generator = new FakeGenerator();
        var service = ChatService(state, generator);
        var chat = await service.CreateAsync(null, default);
        using var cancellation = new CancellationTokenSource();
        var result = await service.SendMessageAsync(chat.Id, " hello   world ", false, 2048, cancellation.Token);
        Assert.Equal("completed", result!.Status);
        Assert.Equal("answer", result.Content);
        Assert.Equal("hello world", state.Chats.Single().Title);
        Assert.Equal(state.UserId, state.Chats.Single().UserId);
        Assert.Collection(state.Messages,
            message => Assert.Equal(ChatMessageRole.User, message.Role),
            message => Assert.Equal(ChatMessageStatus.Completed, message.Status));
        Assert.Empty(generator.History);
        Assert.Equal(2048, generator.ContextTokens);
        Assert.Equal(cancellation.Token, generator.Token);
    }

    [Fact]
    public async Task ConversationHistoryExcludesNewAndFailedMessages()
    {
        var state = new State();
        var generator = new FakeGenerator();
        var service = ChatService(state, generator);
        var chat = await service.CreateAsync(null, default);
        await service.SendMessageAsync(chat.Id, "first", false, null, default);
        state.AddMessages(new ChatMessage { ChatId = chat.Id, Role = ChatMessageRole.Assistant, Status = ChatMessageStatus.Failed, Content = "failed" });
        await service.SendMessageAsync(chat.Id, "second", false, null, default);
        Assert.Equal(new[] { new ConversationTurn("user", "first"), new ConversationTurn("assistant", "answer") }, generator.History);
    }

    [Fact]
    public async Task ClientCancellationPropagatesAndFailureIsSavedWithIndependentToken()
    {
        var state = new State();
        using var cancellation = new CancellationTokenSource();
        var error = new OperationCanceledException(cancellation.Token);
        var service = ChatService(state, new FakeGenerator { Error = error, OnGenerate = cancellation.Cancel });
        var chat = await service.CreateAsync(null, default);
        // Cancel inside generation, after the chat lock and initial messages have been acquired.
        var thrown = await Assert.ThrowsAsync<OperationCanceledException>(() => service.SendMessageAsync(chat.Id, "hello", false, null, cancellation.Token));
        Assert.True(cancellation.IsCancellationRequested);
        Assert.Same(error, thrown);
        Assert.Equal(ChatMessageStatus.Failed, state.Messages.Last().Status);
        Assert.Equal(CancellationToken.None, state.LastSaveToken);
    }
    [Fact]
    public async Task FailedAnswerIsPersistedWithoutProviderDetails()
    {
        var state = new State();
        var service = ChatService(state, new FakeGenerator { Error = new InvalidOperationException("provider-secret") });
        var chat = await service.CreateAsync(null, default);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SendMessageAsync(chat.Id, "hello", false, null, default));
        var response = Assert.Single(state.Messages, message => message.Role == ChatMessageRole.Assistant);
        Assert.Equal(ChatMessageStatus.Failed, response.Status);
        Assert.DoesNotContain("provider-secret", response.Error);
        Assert.Equal(CancellationToken.None, state.LastSaveToken);
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("whitespace")]
    public async Task BlankAnswerIsSavedAsFailure(string scenario)
    {
        var state = new State();
        var generator = new FakeGenerator { Answer = scenario == "empty" ? "" : " \t\n" };
        var service = ChatService(state, generator);
        var chat = await service.CreateAsync(null, default);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SendMessageAsync(chat.Id, "hello", false, null, default));
        var message = state.Messages.Last();
        Assert.Equal(ChatMessageStatus.Failed, message.Status);
        Assert.False(string.IsNullOrWhiteSpace(message.Error));
        Assert.Equal(1, generator.Calls);
    }

    [Fact]
    public async Task EmptyLegacyAnswersAreExcludedFromModelHistory()
    {
        var state = new State();
        var generator = new FakeGenerator();
        var service = ChatService(state, generator);
        var chat = await service.CreateAsync(null, default);
        state.AddMessages(new ChatMessage { ChatId = chat.Id, Role = ChatMessageRole.Assistant, Content = " \t", Status = ChatMessageStatus.Completed });
        await service.SendMessageAsync(chat.Id, "hello", false, null, default);
        Assert.Empty(generator.History);
    }

    [Fact]
    public async Task MissingDocumentsFailMessageBeforeGeneration()
    {
        var state = new State();
        var generator = new FakeGenerator();
        var service = ChatService(state, generator);
        var chat = await service.CreateAsync(null, default);
        await Assert.ThrowsAsync<NoReadableDocumentsException>(() => service.SendMessageAsync(chat.Id, "hello", true, null, default));
        Assert.Equal(0, generator.Calls);
        Assert.Equal(ChatMessageStatus.Failed, state.Messages.Last().Status);
    }

    [Fact]
    public async Task FiveWrongPasswordsLockAccountAndCreateNoSession()
    {
        var state = new State();
        var service = Accounts(state);
        await service.CreateAsync("test", "valid-test-password", "user", "account-test", default);
        for (var i = 0; i < 5; i++) Assert.Null(await service.LoginAsync("test", "wrong", default));
        Assert.True(state.Users.Single().LockoutEndUtc > DateTime.UtcNow);
        Assert.Null(await service.LoginAsync("test", "valid-test-password", default));
        Assert.Empty(state.Sessions);
    }

    [Fact]
    public async Task LoginNormalizesNameAndLogoutRevokesSession()
    {
        var state = new State();
        var service = Accounts(state);
        await service.CreateAsync("Test", "valid-test-password", "user", "account-test", default);
        var login = await service.LoginAsync("  TEST  ", "valid-test-password", default);
        Assert.NotNull(login);
        state.SessionId = login.SessionId;
        Assert.True(await service.ValidateSessionAsync(login.User.Id, login.SessionId, "user", default));
        Assert.False(await service.ValidateSessionAsync(login.User.Id, login.SessionId, "admin", default));
        await service.LogoutAsync(default);
        Assert.False(await service.ValidateSessionAsync(login.User.Id, login.SessionId, "user", default));
    }

    [Fact]
    public async Task LoginCannotSucceedWhenSessionCreationIsRejected()
    {
        var state = new State { RejectNewSessions = true };
        var service = Accounts(state);
        await service.CreateAsync("test", "valid-test-password", "user", "account-test", default);
        Assert.Null(await service.LoginAsync("test", "valid-test-password", default));
        Assert.Empty(state.Sessions);
    }

    [Fact]
    public async Task OwnAccountAndLastAdministratorCannotBeDeleted()
    {
        var state = new State();
        var service = Accounts(state);
        Assert.Equal(DeleteAccountResult.OwnAccount, await service.DeleteAsync(state.UserId, "account-test", default));
        Assert.Equal(0, state.DeletionTransactions);
        var admin = await service.CreateAsync("admin", "valid-test-password", "admin", "account-test", default);
        Assert.Equal(DeleteAccountResult.LastAdministrator, await service.DeleteAsync(admin!.Id, "account-test", default));
        Assert.Single(state.Users);
        Assert.True(state.TransactionDisposed);
        Assert.False(state.TransactionCommitted);
    }

    [Fact]
    public async Task DeletionCommitsOnlyWhenAnotherAdministratorRemains()
    {
        var state = new State();
        var service = Accounts(state);
        var first = await service.CreateAsync("first", "valid-test-password", "admin", "account-test", default);
        await service.CreateAsync("second", "valid-test-password", "admin", "account-test", default);
        Assert.Equal(DeleteAccountResult.Deleted, await service.DeleteAsync(first!.Id, "account-test", default));
        Assert.Single(state.Users);
        Assert.True(state.TransactionCommitted);
        Assert.True(state.TransactionDisposed);
    }

    [Fact]
    public async Task ConfigurationAuthorIsRetainedWithoutDeletingTheirAccountOrCommitting()
    {
        var state = new State();
        var service = Accounts(state);
        var author = await service.CreateAsync("author", "valid-test-password", "admin", "account-test", default);
        await service.CreateAsync("other-admin", "valid-test-password", "admin", "account-test", default);
        state.ConfigurationAuthorId = author!.Id;
        Assert.Equal(DeleteAccountResult.AuthoredConfiguration, await service.DeleteAsync(author.Id, "account-test", default));
        Assert.Equal(2, state.Users.Count);
        Assert.False(state.TransactionCommitted);
        Assert.True(state.TransactionDisposed);
    }

    [Fact]
    public async Task BootstrapRequiresSafeCredentialsOnlyForEmptyStore()
    {
        var state = new State();
        var service = Accounts(state);
        var error = await Assert.ThrowsAsync<InvalidInitialAdministratorException>(() => service.BootstrapAsync("admin", "s3cr3t"));
        Assert.DoesNotContain("s3cr3t", error.Message);
        Assert.Empty(state.Users);
        await service.BootstrapAsync("admin", "valid-test-password");
        await service.BootstrapAsync(null, null);
        Assert.Single(state.Users);
        Assert.Equal("admin", state.Users.Single().Role);
    }

    private static AccountService Accounts(State state) => new(state, state, new doc_reader.Infrastructure.Authentication.UserPasswordHasher(), state, PaginationOptions.Default, new FakeDocuments(), SessionLifetimeOptions.Default, TimeProvider.System, LoginProtectionOptions.Default);
    private static ChatService ChatService(State state, FakeGenerator generator) => new(state, generator,
        new ChatHistoryOptions(12), PaginationOptions.Default, NullLogger<ChatService>.Instance, state, new FakeDocuments(), new AllowGenerationAccess(), new ImmediateInferenceExecutor(), inputLimits: TestPromptLimits.Default);

    internal sealed class FakeDocuments : IDocumentLibrary
    {
        public IReadOnlyList<SourceDocument> Documents { get; init; } = [];
        public int Loads { get; private set; }
        public IReadOnlyList<string> SupportedExtensions => [".txt"];
        public Task<IReadOnlyList<SourceDocument>> LoadAsync(CancellationToken cancellationToken) { Loads++; return Task.FromResult(Documents); }
        public Task ValidateAsync(IReadOnlyList<SourceDocument> documents, CancellationToken token) => Task.CompletedTask;
        public Task EnsureHistoryReadableAsync(IReadOnlyList<ChatMessage> messages, CancellationToken token) => Task.CompletedTask;
        public Task<IReadOnlyDictionary<long, IReadOnlyList<doc_reader.Application.DTO.Documents.DocumentLinkResponse>>> GetDocumentLinksAsync(IReadOnlyList<ChatMessage> messages, CancellationToken token) =>
            Task.FromResult<IReadOnlyDictionary<long, IReadOnlyList<doc_reader.Application.DTO.Documents.DocumentLinkResponse>>>(messages.ToDictionary(message => message.Id,
                message => (IReadOnlyList<doc_reader.Application.DTO.Documents.DocumentLinkResponse>)Documents.Where(document => document.DocumentId.HasValue && message.DocumentReferences.Any(reference => reference.DocumentId == document.DocumentId))
                    .Select(document => new doc_reader.Application.DTO.Documents.DocumentLinkResponse(document.DocumentId!.Value, DocumentLinks.DisplayName(document.Source))).ToArray()));
        public Task<IReadOnlyList<ChatMessage>> FilterHistoryAsync(IReadOnlyList<ChatMessage> messages, CancellationToken token) => Task.FromResult(messages);
    }

    internal sealed class FakeGenerator : IAnswerGenerator
    {
        public int Calls { get; private set; }
        public string Answer { get; set; } = "answer";
        public Exception? Error { get; init; }
        public Action? OnGenerate { get; init; }
        public Func<Func<string, CancellationToken, Task>, CancellationToken, Task>? OnStream { get; set; }
        public IReadOnlyList<SourceDocument> Documents { get; private set; } = [];
        public IReadOnlyList<ConversationTurn> History { get; private set; } = [];
        public int? ContextTokens { get; private set; }
        public CancellationToken Token { get; private set; }
        public async Task<string> QueryModelAsync(string prompt, CancellationToken cancellationToken = default, Func<CancellationToken, Task>? validateAccess = null)
        {
            if (validateAccess is not null) await validateAccess(cancellationToken);
            Calls++; OnGenerate?.Invoke();
            if (Error is not null) throw Error;
            if (validateAccess is not null) await validateAccess(cancellationToken);
            return "answer";
        }
        public Task<string> QueryDocumentsAsync(string prompt, IReadOnlyList<SourceDocument> documents, CancellationToken cancellationToken = default, Func<CancellationToken, Task>? validateAccess = null)
        { Documents = documents; return QueryModelAsync(prompt, cancellationToken, validateAccess); }
        public async Task<ChatAnswer> AnswerInConversationAsync(string prompt, IReadOnlyList<ConversationTurn> history, bool useDocuments, IReadOnlyList<SourceDocument> documents, int? contextTokens = null, CancellationToken cancellationToken = default, Func<CancellationToken, Task>? validateAccess = null, Func<string, CancellationToken, Task>? onDelta = null)
        {
            if (validateAccess is not null) await validateAccess(cancellationToken);
            Calls++; History = history; Documents = documents; ContextTokens = contextTokens; Token = cancellationToken;
            OnGenerate?.Invoke();
            if (Error is not null) throw Error;
            if (validateAccess is not null) await validateAccess(cancellationToken);
            if (onDelta is not null)
            {
                if (OnStream is not null) await OnStream(onDelta, cancellationToken);
                else if (Answer.Length > 0) await onDelta(Answer, cancellationToken);
            }
            return new ChatAnswer(Answer, useDocuments, documents.Count, documents.Select(document => document.Source).ToArray());
        }
    }

    // A deterministic store for use-case tests; SQL semantics are exercised by the PostgreSQL smoke test.
    private sealed class LoginTransaction : IStoreTransaction
    {
        public Task CommitAsync(CancellationToken token) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    internal sealed class State : IAccountStore, IChatStore, ICurrentUser, IStoreTransaction
    {
        public Guid UserId { get; } = Guid.NewGuid();
        public Guid SessionId { get; set; }
        public List<AppUser> Users { get; } = [];
        public List<AuthSession> Sessions { get; } = [];
        public List<Chat> Chats { get; } = [];
        public List<ChatMessage> Messages { get; } = [];
        public List<AuditEvent> AuthenticationEvents { get; } = [];
        public Exception? ListUsersError { get; set; }
        public int DeletionTransactions { get; private set; }
        public bool TransactionCommitted { get; private set; }
        public bool TransactionDisposed { get; private set; }
        public CancellationToken LastSaveToken { get; private set; }
        public Task<bool> AnyUsersAsync(CancellationToken token) => Task.FromResult(Users.Count != 0);
        public Task<AppUser?> FindByNameAsync(string name, CancellationToken token) => Task.FromResult(Users.SingleOrDefault(user => user.NormalizedUsername == name));
        public Task<IStoreTransaction> BeginLoginAsync(CancellationToken token) => Task.FromResult<IStoreTransaction>(new LoginTransaction());
        public Task<AppUser?> FindForLoginAsync(string name, CancellationToken token) => FindByNameAsync(name, token);
        public Task<AppUser?> FindByIdAsync(Guid id, CancellationToken token) => Task.FromResult(Users.SingleOrDefault(user => user.Id == id));
        public Task<IReadOnlyList<AppUser>> ListAsync(Guid actorId, int offset, int limit, string? search, CancellationToken token) => ListUsersError is not null
            ? Task.FromException<IReadOnlyList<AppUser>>(ListUsersError)
            : Task.FromResult<IReadOnlyList<AppUser>>(Users.Where(user => search is null || user.Username.Contains(search, StringComparison.OrdinalIgnoreCase))
                .OrderBy(user => user.CreatedAtUtc).ThenBy(user => user.Id).Skip(offset).Take(limit).ToArray());
        public Task<bool> TryCreateAsync(Guid actorId, AppUser user, string requestId, DateTime occurredAtUtc, CancellationToken token) { if (Users.Any(existing => existing.NormalizedUsername == user.NormalizedUsername)) return Task.FromResult(false); Users.Add(user); return Task.FromResult(true); }
        public Task CreateInitialAdminAsync(AppUser admin, CancellationToken token) { Users.Add(admin); return Task.CompletedTask; }
        public bool RejectNewSessions { get; init; }
        public Task<bool> TryCreateSessionAsync(AuthSession session, string expectedRole, CancellationToken token)
        {
            if (RejectNewSessions || !Users.Any(user => user.Id == session.UserId && user.Role == expectedRole)) return Task.FromResult(false);
            Sessions.Add(session);
            return Task.FromResult(true);
        }
        internal Action? OnSave { get; set; }
        public Task SaveAsync(CancellationToken token) { LastSaveToken = token; OnSave?.Invoke(); return Task.CompletedTask; }
        public void AddAuthenticationEvent(AuditEvent entry) => AuthenticationEvents.Add(entry);
        public Task<bool> IsSessionValidAsync(Guid userId, Guid sessionId, DateTime now, CancellationToken token) => Task.FromResult(Sessions.Any(session => session.Id == sessionId && session.UserId == userId && session.ExpiresAtUtc > now));
        public Task RevokeSessionAsync(Guid sessionId, CancellationToken token, string? requestId = null, DateTime? occurredAtUtc = null)
        {
            var session = Sessions.SingleOrDefault(item => item.Id == sessionId);
            if (session is not null)
                AddAuthenticationEvent(AuthenticationAudit.Create(AuthenticationEventKind.Logout, session.UserId, occurredAtUtc ?? DateTime.UtcNow, requestId));
            Sessions.RemoveAll(item => item.Id == sessionId);
            return Task.CompletedTask;
        }
        public Task<IStoreTransaction> BeginDeletionAsync(Guid actorId, CancellationToken token) { DeletionTransactions++; return Task.FromResult<IStoreTransaction>(this); }
        public Task<AppUser?> FindForDeletionAsync(Guid id, CancellationToken token) => FindByIdAsync(id, token);
        public Task<bool> OtherAdminExistsAsync(Guid id, CancellationToken token) => Task.FromResult(Users.Any(user => user.Id != id && user.Role == "admin"));
        public Task<bool> HasOwnedDocumentsAsync(Guid id, CancellationToken token) => Task.FromResult(false);
        public Guid? ConfigurationAuthorId { get; set; }
        public Task<bool> HasAuthoredConfigurationAsync(Guid id, CancellationToken token) => Task.FromResult(ConfigurationAuthorId == id);
        public Task DeleteAsync(Guid actorId, AppUser user, string requestId, DateTime occurredAtUtc, CancellationToken token) { Users.Remove(user); return Task.CompletedTask; }
        public Task CommitAsync(CancellationToken token) { TransactionCommitted = true; return Task.CompletedTask; }
        public ValueTask DisposeAsync() { TransactionDisposed = true; return ValueTask.CompletedTask; }
        public Task<IReadOnlyList<ChatSummaryResponse>> ListAsync(Guid ownerId, int offset, int limit, CancellationToken token) => Task.FromResult<IReadOnlyList<ChatSummaryResponse>>(Chats.Where(chat => chat.UserId == ownerId && chat.AgentId == null).OrderByDescending(chat => chat.UpdatedAtUtc).ThenBy(chat => chat.Id).Skip(offset).Take(limit).Select(chat => new ChatSummaryResponse(chat.Id, chat.Title, chat.CreatedAtUtc, chat.UpdatedAtUtc, Messages.Count(message => message.ChatId == chat.Id))).ToArray());
        public Task<Chat?> FindOwnedAsync(Guid ownerId, Guid chatId, CancellationToken token) => Task.FromResult(Chats.SingleOrDefault(chat => chat.Id == chatId && chat.UserId == ownerId && chat.AgentId == null));
        public async Task<Chat?> RenameAsync(Guid ownerId, Guid chatId, string title, CancellationToken token)
        {
            var chat = await FindOwnedAsync(ownerId, chatId, token);
            if (chat is not null) { chat.Title = title; chat.UpdatedAtUtc = DateTime.UtcNow; }
            return chat;
        }
        public async Task<IReadOnlyList<ChatMessage>?> GetMessagesAsync(Guid ownerId, Guid chatId, long? beforeId, int limit, CancellationToken token) =>
            await FindOwnedAsync(ownerId, chatId, token) is null ? null : Messages.Where(message => message.ChatId == chatId && (!beforeId.HasValue || message.Id < beforeId)).OrderByDescending(message => message.Id).Take(limit).Reverse().ToArray();
        public async Task<bool> HasUserMessagesAsync(Guid ownerId, Guid chatId, CancellationToken token) =>
            await FindOwnedAsync(ownerId, chatId, token) is not null && Messages.Any(message => message.ChatId == chatId && message.Role == ChatMessageRole.User);
        public async Task<IReadOnlyList<ChatMessage>> GetHistoryAsync(Guid ownerId, Guid chatId, long excludedMessageId, int limit, CancellationToken token)
        {
            if (await FindOwnedAsync(ownerId, chatId, token) is null) throw new ResourceAccessDeniedException();
            return Messages.Where(message => message.ChatId == chatId && message.Id != excludedMessageId && message.Status == ChatMessageStatus.Completed).OrderByDescending(message => message.Id).Take(limit).Reverse().ToArray();
        }
        public void Add(Chat chat) => Chats.Add(chat);
        public void AddMessages(params ChatMessage[] messages) { foreach (var message in messages) { message.Id = Messages.Count + 1; Messages.Add(message); } }
        public void Remove(Chat chat) => Chats.Remove(chat);
    }
}
