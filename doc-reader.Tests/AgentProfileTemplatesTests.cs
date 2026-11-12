using doc_reader.Application.DTO.Agents;
using doc_reader.Application.Services;
using Xunit;

namespace doc_reader.Tests;

public sealed class AgentProfileTemplatesTests
{
    [Fact]
    public void ProfilesKeepExplicitScopesAndUseTheProvidedSharedModel()
    {
        var generalSource = Guid.NewGuid(); var geologicalSource = Guid.NewGuid(); var user = Guid.NewGuid();
        var model = new AgentModelSettings("configured-shared-model", null, null, null);
        var access = new AccessPolicy([user], []);
        var general = AgentProfileTemplates.Create("general", model, [generalSource], access);
        var geologist = AgentProfileTemplates.Create("geologist", model, [geologicalSource], access);
        Assert.Equal("Общий помощник", general.Name);
        Assert.Equal("Геолог", geologist.Name);
        Assert.Equal(AgentStatus.Draft, general.Status);
        Assert.Equal(AgentStatus.Draft, geologist.Status);
        Assert.True(general.RequiresDocumentGrounding);
        Assert.True(geologist.RequiresDocumentGrounding);
        Assert.Equal(model, general.Model); Assert.Equal(model, geologist.Model);
        Assert.Equal(new[] { generalSource }, general.KnowledgeSourceIds);
        Assert.Equal(new[] { geologicalSource }, geologist.KnowledgeSourceIds);
        Assert.Equal(new[] { user }, geologist.Access.UserIds);
        Assert.Empty(geologist.AllowedTools);
        Assert.Contains("координаты", geologist.SystemInstructions);
        Assert.Contains("интервалы", geologist.SystemInstructions);
        Assert.Contains("единицы", geologist.SystemInstructions);
        Assert.Contains("противоречивых", geologist.SystemInstructions);
        Assert.Contains("запасы", geologist.SystemInstructions);
        Assert.Contains("страницы", geologist.SystemInstructions);
    }

    [Fact]
    public void UnknownProfileIsRejected()
    {
        Assert.Throws<ArgumentException>(() => AgentProfileTemplates.Create("unknown", new("local", null, null, null), [], new([], [])));
    }
}
