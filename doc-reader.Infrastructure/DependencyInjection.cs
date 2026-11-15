using doc_reader.Application.Contracts;
using doc_reader.Application.Services;
using doc_reader.Infrastructure.AI;
using doc_reader.Infrastructure.Authentication;
using doc_reader.Infrastructure.Configuration;
using doc_reader.Infrastructure.Documents;
using doc_reader.Infrastructure.Health;
using doc_reader.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace doc_reader.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, string connectionString, BackendOptions options, HealthProbeOptions probes)
    {
        services.AddDbContext<ChatDbContext>(database => database.UseNpgsql(connectionString));
        services.AddScoped<IChatOperationLock, PostgresChatOperationLock>();
        services.AddSingleton(options);
        services.AddSingleton(new doc_reader.Application.Options.SystemStatusOptions(probes.Timeout));
        services.AddSingleton<IRuntimeSettings, RuntimeSettings>();
        services.AddScoped<ISystemAdministrationStore, EfSystemAdministrationStore>();
        services.AddSingleton<ISystemHealth, SystemHealth>();
        services.AddScoped<SystemAdministrationService>();
        services.AddSingleton<IInferenceExecutor>(provider => new InferenceExecutor(options.InferenceRequests, settings: provider.GetRequiredService<IRuntimeSettings>()));
        services.AddSingleton<RagPipeline>(provider => new RagPipeline(options, provider.GetRequiredService<IDocumentScopeValidator>(), provider.GetRequiredService<IInferenceExecutor>()));
        services.AddSingleton<IAnswerGenerator>(provider => provider.GetRequiredService<RagPipeline>());
        services.AddSingleton<IDocumentIndex>(provider => provider.GetRequiredService<RagPipeline>());
        services.AddSingleton<IAgentAnswerGenerator>(provider => provider.GetRequiredService<RagPipeline>());
        services.AddSingleton<IGeologicalDraftSummarizer>(provider => provider.GetRequiredService<RagPipeline>());
        services.AddScoped<IAgentMessageStore, EfAgentMessageStore>();
        services.AddScoped<ISamplingContextStore, EfSamplingContextStore>();
        services.AddScoped<IAgentDocumentStore, EfAgentDocumentStore>();
        services.AddScoped<IAgentDocumentLibrary, AgentDocumentLibrary>();
        services.AddSingleton<IGeologicalDraftInspector, GeologicalDraftInspector>();
        services.AddScoped<IDocumentLibrary, FileDocumentLibrary>();
        services.AddScoped<IDocumentCatalogStore, EfDocumentCatalogStore>();
        services.AddScoped<IDocumentFileCatalog, DocumentFileCatalog>();
        services.AddScoped<IAgentConfigurationStore, EfAgentConfigurationStore>();
        services.AddScoped<IKnowledgeSourceStore, EfKnowledgeSourceStore>();
        services.AddScoped<IProcessingJobStore, EfProcessingJobStore>();
        services.AddScoped<IDocumentProcessingStore, EfDocumentProcessingStore>();
        services.AddScoped<DocumentProcessingService>();
        services.AddScoped<IAuditStore, EfAuditStore>();
        services.AddScoped<IAuditFailureWriter, EfAuditFailureWriter>();
        services.AddSingleton(provider => new doc_reader.Infrastructure.Hosting.AuditFailureBuffer(
            Path.Combine(options.Storage.KeyPath, "audit-failure-outbox"),
            provider.GetRequiredService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>(),
            provider.GetRequiredService<doc_reader.Infrastructure.Hosting.AuditFailureBufferOptions>().MaxBytes));
        services.AddSingleton<IAuditFailureBuffer>(provider => provider.GetRequiredService<doc_reader.Infrastructure.Hosting.AuditFailureBuffer>());
        services.AddScoped<IGroupMembershipStore, EfGroupMembershipStore>();
        services.AddScoped<IIdentityCatalogStore, EfIdentityCatalogStore>();
        services.AddScoped<IUserRoleStore, EfUserRoleStore>();
        services.AddScoped<IDepartmentStore, EfDepartmentStore>();
        services.AddSingleton<IDocumentTextExtractor>(_ => new DocumentTextExtractor(options.Extraction));
        services.AddSingleton<IDocumentContentReader, DocumentContentReader>();
        services.AddSingleton<IDocumentFileReader, DocumentFileReader>();
        services.AddSingleton<IDocumentSourceDeleter, WindowsDocumentSourceDeleter>();
        services.AddSingleton<IDocumentScopeValidator, DocumentScopeValidator>();
        services.AddScoped<IChatStore, EfChatStore>();
        services.AddScoped<IMessageRequestStore, EfMessageRequestStore>();
        services.AddScoped<IAgentChatStore, EfAgentChatStore>();
        services.AddScoped<IAccountStore, EfAccountStore>();
        services.AddSingleton<IGenerationAccessValidator, GenerationAccessValidator>();
        services.AddSingleton<IToolAccessValidator, ToolAccessValidator>();
        services.AddScoped<IUserPasswordHasher, UserPasswordHasher>();
        services.AddServiceHealth(probes, options);
        return services;
    }
}
