using System.Text.Json;
using doc_reader.Application.Contracts;
using doc_reader.Application.Exceptions;
using doc_reader.Application.Options;
using doc_reader.Application.Services;
using doc_reader.Infrastructure.Authentication;
using doc_reader.Infrastructure.Configuration;
using doc_reader.Infrastructure.Documents;
using doc_reader.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace doc_reader.Api.Commands;

public static class DocumentCommands
{
    public static async Task<int> RunAsync(string[] args)
    {
        try
        {
            if (args.Length < 1 || args.Length % 2 != 1) throw new ArgumentException();
            var operation = args[0];
            var allowed = operation switch
            {
                "register" => new[] { "--username", "--file", "--owner", "--users", "--groups", "--sources" },
                "sources" => ["--username", "--id", "--sources"],
                "access" => ["--username", "--id", "--users", "--groups"],
                "enable" or "disable" or "refresh" => ["--username", "--id"],
                "owner" => ["--username", "--id", "--owner"],
                _ => throw new ArgumentException()
            };
            var flags = new Dictionary<string, string>(StringComparer.Ordinal);
            for (var index = 1; index < args.Length; index += 2)
                if (!allowed.Contains(args[index], StringComparer.Ordinal) || !flags.TryAdd(args[index], args[index + 1])) throw new ArgumentException();

            string Required(string key) => flags.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value : throw new ArgumentException();
            static Guid Id(string value) => Guid.TryParse(value, out var id) && id != Guid.Empty ? id : throw new ArgumentException();
            Guid[] Ids(string key) => !flags.TryGetValue(key, out var value) || value == "none" ? [] : value.Split(',').Select(Id).Distinct().ToArray();
            var username = Required("--username");
            var documentId = operation == "register" ? Guid.Empty : Id(Required("--id"));
            var ownerId = operation is "register" or "owner" ? Id(Required("--owner")) : Guid.Empty;
            var relativePath = operation == "register" ? Required("--file") : "";
            var users = Ids("--users");
            var groups = Ids("--groups");

            var configuration = new ConfigurationManager();
            configuration.AddEnvironmentVariables();
            if (string.IsNullOrWhiteSpace(configuration["DOCUMENT_ADMIN_PASSWORD_FILE"]))
                throw new ApplicationConfigurationException("Set DOCUMENT_ADMIN_PASSWORD_FILE to a protected administrator password file.");
            SecretConfiguration.AddSecretFile(configuration, "DOCUMENT_ADMIN_PASSWORD");
            var options = BackendOptions.Read(configuration, Directory.GetCurrentDirectory());
            await using var database = new ChatDbContextFactory().CreateDbContext([]);
            if ((await database.Database.GetPendingMigrationsAsync()).Any())
                throw new ApplicationConfigurationException("Apply backend migrations before running document maintenance commands.");
            var accountsStore = new EfAccountStore(database);
            var catalog = new EfDocumentCatalogStore(database);
            var reader = new DocumentContentReader(options, new MaintenanceSettings(database));
            var library = new FileDocumentLibrary(catalog, reader, new MaintenanceUser());
            var accounts = new AccountService(accountsStore, new EfChatStore(database), new UserPasswordHasher(),
                new MaintenanceUser(), PaginationOptions.Default, library, options.Sessions, TimeProvider.System, options.LoginProtection);
            var login = await accounts.LoginAsync(username, configuration["DOCUMENT_ADMIN_PASSWORD"]!, CancellationToken.None);
            if (login is null) { Console.Error.WriteLine("invalid_credentials"); return 3; }
            try
            {
                var service = new DocumentCatalogService(catalog, reader);
                var requestId = "maintenance-" + Guid.NewGuid().ToString("N");
                switch (operation)
                {
                    case "register":
                        documentId = (await service.RegisterAsync(login.User.Id, ownerId, relativePath, users, groups, requestId, CancellationToken.None, Ids("--sources"))).Id;
                        break;
                    case "sources":
                        await service.ReplaceSourcesAsync(login.User.Id, documentId, Ids("--sources"), requestId, CancellationToken.None);
                        break;
                    case "access":
                        await service.ReplaceAccessAsync(login.User.Id, documentId, users, groups, requestId, CancellationToken.None);
                        break;
                    case "owner":
                        await service.SetOwnerAsync(login.User.Id, documentId, ownerId, requestId, CancellationToken.None);
                        break;
                    case "refresh":
                        await service.RefreshAsync(login.User.Id, documentId, requestId, CancellationToken.None);
                        break;
                    default:
                        await service.SetEnabledAsync(login.User.Id, documentId, operation == "enable", requestId, CancellationToken.None);
                        break;
                }
                Console.WriteLine(JsonSerializer.Serialize(new { operation, documentId, requestId, status = "completed" }));
                return 0;
            }
            finally { await accountsStore.RevokeSessionAsync(login.SessionId, CancellationToken.None); }
        }
        catch (ApplicationConfigurationException) { Console.Error.WriteLine("Configuration error: check document maintenance settings; values omitted."); }
        catch (ResourceAccessDeniedException) { Console.Error.WriteLine("access_denied"); return 3; }
        catch (NoReadableDocumentsException) { Console.Error.WriteLine("no_readable_documents"); return 2; }
        catch (DocumentOcrRequiredException) { Console.Error.WriteLine("possible_ocr_required"); return 2; }
        catch (ArgumentException) { Console.Error.WriteLine("invalid_document_command: check command flags and non-empty UUIDs."); }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        { Console.Error.WriteLine("document_already_registered"); return 2; }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation })
        { Console.Error.WriteLine("document_reference_conflict: check owner, users, groups and sources."); return 2; }
        catch (Exception) { Console.Error.WriteLine("document_operation_failed: check storage, database and schema. Configuration values are omitted."); }
        return 1;
    }

    private sealed class MaintenanceUser : ICurrentUser
    {
        public Guid UserId => throw new InvalidOperationException("Maintenance does not impersonate an HTTP principal.");
        public Guid SessionId => throw new InvalidOperationException("Maintenance does not impersonate an HTTP principal.");
    }

    private sealed class MaintenanceSettings(ChatDbContext database) : IRuntimeSettings
    {
        public async Task<doc_reader.Application.DTO.Administration.SystemSettingsResponse> ReadAsync(CancellationToken token)
        {
            var row = await database.Set<doc_reader.Domain.Entities.SystemSettings>().AsNoTracking().SingleAsync(token);
            return new(row.MaxFileSizeBytes, row.ModelTimeoutSeconds, row.MaxConcurrentJobs);
        }
    }
}
