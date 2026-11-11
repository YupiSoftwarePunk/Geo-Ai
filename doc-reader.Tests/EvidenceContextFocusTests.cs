using doc_reader.Domain.Entities;
using doc_reader.Infrastructure.AI;
using Xunit;

namespace doc_reader.Tests;

public sealed class EvidenceContextFocusTests
{
    [Fact]
    public void IdentifierSelectsContiguousLinesAndMarksFragmentAsTruncated()
    {
        var reference = new DocumentFragmentReference(Guid.NewGuid(), Guid.NewGuid(), null, 0, 3, null, "hash", null, null);
        var passage = new ConversationContextBuilder.Passage("source.txt", "лишнее\nдо\nГоризонт ДЛ-99: доломит\nпосле\nлишнее", reference);
        var (focused, matched) = EvidenceContextFocus.Focus(passage, "Что содержит ДЛ-99?");
        Assert.True(matched);
        Assert.Contains("Горизонт ДЛ-99: доломит", focused.Text);
        Assert.Contains(focused.Text, passage.Text);
        Assert.True(focused.Reference!.IsTruncated);
        Assert.Equal(reference.ChunkId, focused.Reference.ChunkId);
    }

    [Fact]
    public void NoIdentifierMatchPreservesOriginalEvidence()
    {
        var passage = new ConversationContextBuilder.Passage("source.txt", "Текст без указанного номера");
        var (focused, matched) = EvidenceContextFocus.Focus(passage, "Что содержит ДЛ-99?");
        Assert.False(matched);
        Assert.Equal(passage, focused);
    }
}
