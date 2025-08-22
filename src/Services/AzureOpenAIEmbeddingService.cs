using Azure;
using Azure.AI.OpenAI;
using Microsoft.Extensions.Caching.Memory;
using System.Text;
using WikiRAG.Models.DTOs;

namespace WikiRAG.Services;

public class AzureOpenAIEmbeddingService : IEmbeddingService
{
    private readonly AzureOpenAIClient _client;
    private readonly IMemoryCache _cache;
    private readonly ILogger<AzureOpenAIEmbeddingService> _logger;
    private readonly string _deploymentName;
    private readonly int _maxRetries;
    private readonly TimeSpan _baseDelay;

    public AzureOpenAIEmbeddingService(
        AzureOpenAIClient client,
        IMemoryCache cache,
        ILogger<AzureOpenAIEmbeddingService> logger,
        IConfiguration configuration)
    {
        _client = client;
        _cache = cache;
        _logger = logger;
        _deploymentName = configuration["AzureOpenAI:EmbeddingDeploymentName"] ?? "text-embedding-ada-002";
        _maxRetries = configuration.GetValue("AzureOpenAI:MaxRetries", 3);
        _baseDelay = TimeSpan.FromMilliseconds(configuration.GetValue("AzureOpenAI:BaseDelayMs", 1000));
    }

    public async Task<float[]> GenerateEmbeddingAsync(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new ArgumentException("Text cannot be null or whitespace", nameof(text));
        }

        // Check cache first
        var cacheKey = GetCacheKey(text);
        if (_cache.TryGetValue(cacheKey, out float[]? cachedEmbedding) && cachedEmbedding != null)
        {
            _logger.LogDebug("Retrieved embedding from cache for text length: {Length}", text.Length);
            return cachedEmbedding;
        }

        // Truncate text if too long (Azure OpenAI has token limits)
        var truncatedText = TruncateText(text, 8192);
        if (truncatedText != text)
        {
            _logger.LogWarning("Text was truncated from {OriginalLength} to {TruncatedLength} characters", text.Length, truncatedText.Length);
        }

        var embedding = await GenerateEmbeddingWithRetryAsync(truncatedText);
        
        // Cache the result
        _cache.Set(cacheKey, embedding, TimeSpan.FromHours(24));
        
        return embedding;
    }

    public async Task<List<ReadOnlyMemory<float>>> GenerateEmbeddingsAsync(List<string> texts)
    {
        if (texts == null || texts.Count == 0)
        {
            return new List<ReadOnlyMemory<float>>();
        }

        var embeddings = new List<ReadOnlyMemory<float>>();
        var uncachedTexts = new List<(int index, string text)>();

        // Check cache for each text
        for (int i = 0; i < texts.Count; i++)
        {
            var text = texts[i];
            var cacheKey = GetCacheKey(text);
            
            if (_cache.TryGetValue(cacheKey, out float[]? cachedEmbedding) && cachedEmbedding != null)
            {
                embeddings.Add(cachedEmbedding);
            }
            else
            {
                embeddings.Add(null!); // Placeholder
                uncachedTexts.Add((i, text));
            }
        }

        // Generate embeddings for uncached texts in batches
        if (uncachedTexts.Count > 0)
        {
            const int batchSize = 100; // Azure OpenAI batch limit
            for (int i = 0; i < uncachedTexts.Count; i += batchSize)
            {
                var batch = uncachedTexts.Skip(i).Take(batchSize).ToList();
                var batchTexts = batch.Select(x => TruncateText(x.text, 8192)).ToList();
                
                try
                {
                    var batchEmbeddings = await GenerateBatchEmbeddingsWithRetryAsync(batchTexts);
                    
                    for (int j = 0; j < batch.Count; j++)
                    {
                        var (index, originalText) = batch[j];
                        var embedding = batchEmbeddings[j];
                        
                        embeddings[index] = embedding;
                        
                        // Cache the result
                        var cacheKey = GetCacheKey(originalText);
                        _cache.Set(cacheKey, embedding, TimeSpan.FromHours(24));
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to generate batch embeddings for batch starting at index {Index}", i);
                    throw;
                }
            }
        }

        return embeddings;
    }

    public async Task<List<EmbeddingBatch>> GenerateEmbeddingsBatchAsync(List<string> texts, int batchSize = 100)
    {
        var batches = new List<EmbeddingBatch>();
        
        for (int i = 0; i < texts.Count; i += batchSize)
        {
            var batchTexts = texts.Skip(i).Take(batchSize).ToList();
            var batch = new EmbeddingBatch
            {
                Texts = batchTexts
            };

            try
            {
                var truncatedTexts = batchTexts.Select(text => TruncateText(text, 8192)).ToList();
                batch.Embeddings = await GenerateBatchEmbeddingsWithRetryAsync(truncatedTexts);
                batch.IsSuccess = true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to generate embeddings for batch {BatchIndex}", i / batchSize);
                batch.IsSuccess = false;
                batch.ErrorMessage = ex.Message;
            }

            batches.Add(batch);
        }

        return batches;
    }

    private async Task<float[]> GenerateEmbeddingWithRetryAsync(string text)
    {
        for (int attempt = 0; attempt <= _maxRetries; attempt++)
        {
            try
            {
                var embeddingClient = _client.GetEmbeddingClient(_deploymentName);
                var response = await embeddingClient.GenerateEmbeddingAsync(text);
                
                if (response?.Value != null)
                {
                    // Convert ReadOnlyMemory<float> to float[]
                    return response.Value.ToFloats().ToArray();
                }
                
                throw new InvalidOperationException("No embedding data returned from Azure OpenAI");
            }
            catch (RequestFailedException ex) when (ex.Status == 429 && attempt < _maxRetries) // Rate limit
            {
                var delay = TimeSpan.FromMilliseconds(_baseDelay.TotalMilliseconds * Math.Pow(2, attempt));
                _logger.LogWarning("Rate limited by Azure OpenAI. Retrying in {Delay}ms. Attempt {Attempt}/{MaxRetries}", 
                    delay.TotalMilliseconds, attempt + 1, _maxRetries + 1);
                await Task.Delay(delay);
            }
            catch (Exception ex) when (attempt < _maxRetries)
            {
                var delay = TimeSpan.FromMilliseconds(_baseDelay.TotalMilliseconds * Math.Pow(2, attempt));
                _logger.LogWarning(ex, "Error generating embedding. Retrying in {Delay}ms. Attempt {Attempt}/{MaxRetries}", 
                    delay.TotalMilliseconds, attempt + 1, _maxRetries + 1);
                await Task.Delay(delay);
            }
        }

        throw new InvalidOperationException($"Failed to generate embedding after {_maxRetries + 1} attempts");
    }

    private async Task<List<ReadOnlyMemory<float>>> GenerateBatchEmbeddingsWithRetryAsync(List<string> texts)
    {
        for (int attempt = 0; attempt <= _maxRetries; attempt++)
        {
            try
            {
                var embeddingClient = _client.GetEmbeddingClient(_deploymentName);
                var response = await embeddingClient.GenerateEmbeddingsAsync(texts);
                
                if (response?.Value != null && response.Value.Count == texts.Count)
                {
                    return response.Value.Select(embedding => embedding.ToFloats()).ToList();
                }
                
                throw new InvalidOperationException($"Expected {texts.Count} embeddings but got {response?.Value?.Count ?? 0}");
            }
            catch (RequestFailedException ex) when (ex.Status == 429 && attempt < _maxRetries) // Rate limit
            {
                var delay = TimeSpan.FromMilliseconds(_baseDelay.TotalMilliseconds * Math.Pow(2, attempt));
                _logger.LogWarning("Rate limited by Azure OpenAI. Retrying in {Delay}ms. Attempt {Attempt}/{MaxRetries}", 
                    delay.TotalMilliseconds, attempt + 1, _maxRetries + 1);
                await Task.Delay(delay);
            }
            catch (Exception ex) when (attempt < _maxRetries)
            {
                var delay = TimeSpan.FromMilliseconds(_baseDelay.TotalMilliseconds * Math.Pow(2, attempt));
                _logger.LogWarning(ex, "Error generating batch embeddings. Retrying in {Delay}ms. Attempt {Attempt}/{MaxRetries}", 
                    delay.TotalMilliseconds, attempt + 1, _maxRetries + 1);
                await Task.Delay(delay);
            }
        }

        throw new InvalidOperationException($"Failed to generate batch embeddings after {_maxRetries + 1} attempts");
    }

    private static string GetCacheKey(string text)
    {
        using var sha256 = System.Security.Cryptography.SHA256.Create();
        var hash = sha256.ComputeHash(Encoding.UTF8.GetBytes(text));
        return $"embedding_{Convert.ToBase64String(hash)}";
    }

    private static string TruncateText(string text, int maxLength)
    {
        if (text.Length <= maxLength)
        {
            return text;
        }

        // Try to truncate at word boundary
        var truncated = text[..maxLength];
        var lastSpace = truncated.LastIndexOf(' ');
        
        if (lastSpace > maxLength * 0.8) // If we can save at least 20% by cutting at word boundary
        {
            return truncated[..lastSpace];
        }
        
        return truncated;
    }
}
