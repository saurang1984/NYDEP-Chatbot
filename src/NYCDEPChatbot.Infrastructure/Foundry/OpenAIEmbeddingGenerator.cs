using Microsoft.Extensions.Options;
using NYCDEPChatbot.Core.Abstractions;
using NYCDEPChatbot.Core.Options;
using OpenAI;
using OpenAI.Embeddings;

namespace NYCDEPChatbot.Infrastructure.Foundry;

/// <summary>
/// text-embedding-3-small (multilingual) via the Foundry resource's OpenAI v1 endpoint, keyless (Entra ID).
/// The same deployment/dimensions are used for indexing and for query-time embeddings.
/// </summary>
public sealed class OpenAIEmbeddingGenerator(OpenAIClient client, IOptions<FoundryOptions> options) : IEmbeddingGenerator
{
    private readonly EmbeddingClient _client = client.GetEmbeddingClient(options.Value.EmbeddingDeployment);
    private readonly int _dimensions = options.Value.EmbeddingDimensions;

    public async Task<IReadOnlyList<ReadOnlyMemory<float>>> GenerateAsync(IReadOnlyList<string> inputs, CancellationToken cancellationToken)
    {
        if (inputs.Count == 0)
        {
            return [];
        }

        var result = await _client.GenerateEmbeddingsAsync(
            inputs.Select(i => i.Length > 24000 ? i[..24000] : i),
            new EmbeddingGenerationOptions { Dimensions = _dimensions },
            cancellationToken);

        return result.Value.OrderBy(e => e.Index).Select(e => e.ToFloats()).ToList();
    }
}
