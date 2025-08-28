using WikiRAG.Models.DTOs;

namespace WikiRAG.Services;

public interface IEmbeddingService
{
    Task<float[]> GenerateEmbeddingAsync(string text);
    Task<List<ReadOnlyMemory<float>>> GenerateEmbeddingsAsync(List<string> texts);
    Task<List<EmbeddingBatch>> GenerateEmbeddingsBatchAsync(List<string> texts, int batchSize = 100);
}

public class EmbeddingBatch
{
    public List<ReadOnlyMemory<float>> Embeddings { get; set; } = new();
    public List<string> Texts { get; set; } = new();
    public bool IsSuccess { get; set; }
    public string? ErrorMessage { get; set; }
}
