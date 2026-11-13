using Xunit;

namespace doc_reader.Tests;

public sealed class OutOfBandLoggingBoundaryTests
{
    [Fact]
    public void NewDirectConsoleOrTraceWritesRequireAnExplicitReview()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "doc-reader.slnx"))) directory = directory.Parent;
        Assert.NotNull(directory);
        var approved = new[] { "doc-reader/Program.cs", "doc-reader/Commands/DocumentCommands.cs" };
        var violations = new List<string>();
        foreach (var project in new[] { "doc-reader", "doc-reader.Application", "doc-reader.Infrastructure", "doc-reader.Domain" })
        {
            foreach (var path in Directory.EnumerateFiles(Path.Combine(directory.FullName, project), "*.cs", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(directory.FullName, path).Replace('\\', '/');
                if (relative.Contains("/obj/", StringComparison.Ordinal) || relative.Contains("/bin/", StringComparison.Ordinal) || approved.Contains(relative)) continue;
                var text = File.ReadAllText(path);
                if (text.Contains("Console.Write", StringComparison.Ordinal) || text.Contains("Console.Error.Write", StringComparison.Ordinal) ||
                    text.Contains("Console.Out.Write", StringComparison.Ordinal) || text.Contains("Debug.Write", StringComparison.Ordinal) ||
                    text.Contains("Trace.Write", StringComparison.Ordinal)) violations.Add(relative);
            }
        }
        Assert.Empty(violations);
    }
}
