namespace Inceptus.DiagramEngine.UnitTests.Architecture;

public sealed class PhaseN105NewDiagramArchitectureTests
{






    [Fact]
    public void ReplacementOrderingGuardRejectsRetirementBeforePromotion()
    {
        const string reversed = "oldSession.StateChanged -= HandleSessionStateChanged;\n" +
            "_session = candidateSession;\n" +
            "DisposeDocumentSessionResourcesAsync(\n                oldPointerObserver";

        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertSessionReplacementOrdering(reversed));
    }





    private static void AssertSessionReplacementOrdering(string source)
    {
        // Git checkouts may use LF or CRLF; source retirement order must not depend on that encoding.
        var normalized = source.ReplaceLineEndings("\n");
        string[] stages =
        [
            "_session = candidateSession;",
            "oldSession.StateChanged -=",
            "DisposeDocumentSessionResourcesAsync(\n                oldPointerObserver",
        ];
        var previousPosition = -1;
        foreach (var stage in stages)
        {
            var position = normalized.IndexOf(stage, StringComparison.Ordinal);
            Assert.True(position >= 0, $"Missing replacement stage: {stage}");
            Assert.True(position > previousPosition, $"Replacement stage is out of order: {stage}");
            previousPosition = position;
        }
    }

    private static int CountOccurrences(string source, string value)
    {
        var count = 0;
        var offset = 0;
        while ((offset = source.IndexOf(value, offset, StringComparison.Ordinal)) >= 0)
        {
            count++;
            offset += value.Length;
        }

        return count;
    }

    private static string ReadProductionFile(params string[] path) =>
        File.ReadAllText(Path.Combine([RepositoryRoot, "src", .. path]));

    private static string RepositoryRoot
    {
        get
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null)
            {
                if (File.Exists(Path.Combine(directory.FullName,
                        "Inceptus.DiagramEngine.sln")))
                {
                    return directory.FullName;
                }

                directory = directory.Parent;
            }

            throw new DirectoryNotFoundException("Could not locate the repository root.");
        }
    }
}
