using doc_reader.Application.Services;
using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Xunit;

namespace doc_reader.Tests;

public sealed class ArchitectureTests
{
    [Fact]
    public void DesignTimeFactoryExistsOnlyInInfrastructure()
    {
        var assemblies = new[]
        {
            typeof(Chat).Assembly, typeof(ChatService).Assembly, typeof(ChatDbContext).Assembly,
            typeof(doc_reader.Api.Controllers.HealthController).Assembly
        };
        var factories = assemblies.SelectMany(assembly => assembly.GetTypes())
            .Where(type => !type.IsAbstract && typeof(IDesignTimeDbContextFactory<ChatDbContext>).IsAssignableFrom(type));
        Assert.Equal(typeof(ChatDbContextFactory), Assert.Single(factories));
    }

    [Fact]
    public void DomainDoesNotReferenceOuterLayers()
    {
        var references = typeof(Chat).Assembly.GetReferencedAssemblies();
        Assert.DoesNotContain(references, reference => reference.Name!.StartsWith("doc-reader"));
        Assert.DoesNotContain(references, reference => reference.Name!.StartsWith("Microsoft.AspNetCore") || reference.Name.StartsWith("Microsoft.EntityFrameworkCore"));
    }

    [Fact]
    public void ApplicationReferencesOnlyDomainAmongProjectLayers()
    {
        var references = typeof(ChatService).Assembly.GetReferencedAssemblies();
        Assert.Equal(new[] { "doc-reader.Domain" }, references.Where(reference => reference.Name!.StartsWith("doc-reader")).Select(reference => reference.Name));
        Assert.DoesNotContain(references, reference => reference.Name!.StartsWith("Microsoft.AspNetCore") || reference.Name.StartsWith("Microsoft.EntityFrameworkCore"));
    }

    [Fact]
    public void InfrastructureDoesNotReferenceApi()
    {
        var references = typeof(ChatDbContext).Assembly.GetReferencedAssemblies();
        Assert.DoesNotContain(references, reference => reference.Name == "doc-reader");
    }

    [Fact]
    public void DatabaseModelMatchesSnapshotAndPreservesMigrationHistory()
    {
        using var database = new ChatDbContext(new DbContextOptionsBuilder<ChatDbContext>()
            .UseNpgsql("Host=127.0.0.1;Database=architecture-test;Username=test")
            .Options);
        Assert.False(database.Database.HasPendingModelChanges());
        Assert.Equal(new[] { "20261019110116_InitialChatSchema", "20261020084057_AccountsAndChatOwnership",
            "20261027103712_UsersGroupsAndRoles", "20261027105519_SpecificationRolesAndAccess",
            "20261027114526_DocumentAccessAndProvenance", "20261027125421_AgentsAndKnowledgeSources",
            "20261027131032_ChatAgentVersionBinding", "20261028113313_DocumentMetadataFragmentsAndSources",
            "20261028120610_ProcessingJobsAndAuditAccess", "20261029094345_DepartmentsAndResourceBoundaries",
            "20261102122212_ChatMessageIdempotency", "20261102164222_SystemRuntimeSettings", "20261104093046_MessageFragmentProvenance",
            "20261106114232_DocumentExtractionMetadata", "20261108100454_PdfOcrWarning", "20261108180729_SpreadsheetSnapshots",
            "20261109150959_ProcessingJobStages", "20261110071159_ProcessingJobRefreshes",
            "20261110072903_QueueUnextractedDocuments", "20261111150330_DocumentVersionFamilies", "20261112085150_AgentDocumentGrounding", "20261112133932_AgentSamplingContext", "20261113000100_AuditRetention", "20261113000200_DocumentIndexRemovals", "20261113000300_DocumentVersionBytes", "20261114000100_DocumentSourceDeletions", "20261114171826_LinkPendingMessageRequest" }, database.Database.GetMigrations());
    }
}
