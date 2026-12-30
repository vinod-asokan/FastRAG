using Microsoft.Extensions.Options;
using Qdrant.Client.Grpc;
using static Qdrant.Client.Grpc.Conditions;

namespace FastRag.Services;

/// <summary>Finds passages by meaning. Tests replace it with a stand-in.</summary>
public interface IVectorIndex
{
    /// <summary>Stores the vectors of a document's passages in place of any it had.</summary>
    Task ReplaceAsync(long documentId, IReadOnlyList<long> passageIds, IReadOnlyList<float[]> vectors, CancellationToken cancel = default);

    Task DeleteAsync(long documentId, CancellationToken cancel = default);

    Task<int> CountAsync(long documentId, CancellationToken cancel = default);

    /// <summary>The passages in these documents that are closest in meaning, best match first.</summary>
    Task<IReadOnlyList<long>> SearchAsync(float[] question, IReadOnlyList<long> documentIds, int limit, CancellationToken cancel = default);
}

/// <summary>Keeps one point per passage in Qdrant. The point's id is the passage's id in SQLite, which holds the text.</summary>
public sealed class QdrantIndex(QdrantServer server, IOptions<FastRagOptions> options) : IVectorIndex
{
    private const string DocumentKey = "document";
    private const int BatchSize = 256;

    // Vectors from different models can't be compared, so each search model gets its own collection.
    private readonly string _collection = "passages-" + string.Concat(options.Value.SearchModel.Select(letter => char.IsLetterOrDigit(letter) ? letter : '-'));

    public async Task ReplaceAsync(long documentId, IReadOnlyList<long> passageIds, IReadOnlyList<float[]> vectors, CancellationToken cancel = default)
    {
        await DeleteAsync(documentId, cancel);
        if (vectors.Count == 0) return;

        var client = await server.GetClientAsync(cancel);
        if (!await client.CollectionExistsAsync(_collection, cancel))
        {
            // One segment and a small log keep the files small, because this holds thousands of vectors, not millions.
            await client.CreateCollectionAsync(_collection,
                new VectorParams { Size = (ulong)vectors[0].Length, Distance = Distance.Cosine },
                optimizersConfig: new OptimizersConfigDiff { DefaultSegmentNumber = 1 },
                walConfig: new WalConfigDiff { WalCapacityMb = 4 }, cancellationToken: cancel);
            await client.CreatePayloadIndexAsync(_collection, DocumentKey, PayloadSchemaType.Integer, cancellationToken: cancel);
        }

        var points = passageIds.Zip(vectors, (id, vector) => new PointStruct
        {
            Id = (ulong)id,
            Vectors = vector,
            Payload = { [DocumentKey] = documentId },
        });
        foreach (var batch in points.Chunk(BatchSize))
            await client.UpsertAsync(_collection, batch, wait: true, cancellationToken: cancel);
    }

    public async Task DeleteAsync(long documentId, CancellationToken cancel = default)
    {
        var client = await server.GetClientAsync(cancel);
        if (await client.CollectionExistsAsync(_collection, cancel))
            await client.DeleteAsync(_collection, Match(DocumentKey, documentId), wait: true, cancellationToken: cancel);
    }

    public async Task<int> CountAsync(long documentId, CancellationToken cancel = default)
    {
        var client = await server.GetClientAsync(cancel);
        return await client.CollectionExistsAsync(_collection, cancel)
            ? (int)await client.CountAsync(_collection, Match(DocumentKey, documentId), exact: true, cancellationToken: cancel)
            : 0;
    }

    public async Task<IReadOnlyList<long>> SearchAsync(float[] question, IReadOnlyList<long> documentIds, int limit, CancellationToken cancel = default)
    {
        if (documentIds.Count == 0) return [];
        var client = await server.GetClientAsync(cancel);
        if (!await client.CollectionExistsAsync(_collection, cancel)) return [];

        var found = await client.QueryAsync(_collection, question, filter: Match(DocumentKey, documentIds), limit: (ulong)limit,
            payloadSelector: false, cancellationToken: cancel);
        return [.. found.Select(point => (long)point.Id.Num)];
    }
}
