using doc_reader.Domain.Entities;
using Xunit;

namespace doc_reader.Tests;

public sealed class ProcessingJobStageTests
{
    [Fact]
    public void StageRequiresProcessingAndIsClearedWhenJobFinishes()
    {
        var job = new ProcessingJob();
        Assert.Null(job.Stage);
        Assert.Throws<InvalidOperationException>(() => job.SetStage(ProcessingJobStage.Extracting));

        job.Start(Guid.NewGuid(), DateTime.UtcNow);
        job.SetStage(ProcessingJobStage.Extracting);
        Assert.Equal(ProcessingJobStage.Extracting, job.Stage);
        Assert.Throws<InvalidOperationException>(() => job.SetStage((ProcessingJobStage)99));
        job.SetStage(ProcessingJobStage.Indexing);
        job.Finish(ProcessingFailure.IndexUnavailable, [], null, DateTime.UtcNow);

        Assert.Equal(ProcessingJobState.Failed, job.Status);
        Assert.Null(job.Stage);
        Assert.Throws<InvalidOperationException>(() => job.SetStage(ProcessingJobStage.Chunking));
    }
}
