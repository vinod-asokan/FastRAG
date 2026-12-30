using FastRag.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace FastRag.Tests;

/// <summary>Runs against the real database when FASTRAG_TEST_QDRANT names a Qdrant program, and is skipped otherwise.</summary>
public class QdrantTests
{
    private sealed class QdrantFactAttribute : FactAttribute
    {
        public QdrantFactAttribute()
        {
            if (Program is null) Skip = "Set FASTRAG_TEST_QDRANT to the path of a Qdrant program to run this test.";
        }
    }

    private static string? Program => Environment.GetEnvironmentVariable("FASTRAG_TEST_QDRANT");

    [QdrantFact]
    public async Task Vectors_are_stored_filtered_deleted_and_kept_after_a_restart()
    {
        var folder = Directory.CreateTempSubdirectory("fastrag-test-").FullName;
        var options = Options.Create(new FastRagOptions { DataFolder = folder, QdrantPath = Program! });
        try
        {
            using (var server = new QdrantServer(options, NullLogger<QdrantServer>.Instance))
            {
                var index = new QdrantIndex(server, options);
                Assert.Empty(await index.SearchAsync([1, 0, 0], [1], 5));
                await index.ReplaceAsync(1, [10, 11], [[1, 0, 0], [0, 1, 0]]);
                await index.ReplaceAsync(2, [20], [[0.9f, 0.1f, 0]]);
                Assert.Equal([10, 20, 11], await index.SearchAsync([1, 0, 0], [1, 2], 5));
                Assert.Equal([20], await index.SearchAsync([1, 0, 0], [2], 5));
                await index.ReplaceAsync(1, [12], [[0, 0, 1]]);
                Assert.Equal(1, await index.CountAsync(1));
                await index.DeleteAsync(2);

                // As if the app had been ended by force: a second copy must be able to take over the files.
                using var second = new QdrantServer(options, NullLogger<QdrantServer>.Instance);
                Assert.Equal(1, await new QdrantIndex(second, options).CountAsync(1));
                Assert.Equal([12], await index.SearchAsync([0, 0, 1], [1, 2], 5));
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
