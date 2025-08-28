using System.Text;
using System.Text.RegularExpressions;
using Markdig;
using Markdig.Syntax;
using Markdig.Extensions.Tables;
using WikiRAG.Models;
using WikiRAG.Data;

namespace WikiRAG.Services;

public class SemanticChunkingService : IChunkingService
{
    private readonly IEmbeddingService _embeddingService;
    private readonly ILogger<SemanticChunkingService> _logger;
    private readonly WikiRagDbContext _context;
    private readonly MarkdownPipeline _markdownPipeline;

    public SemanticChunkingService(
        IEmbeddingService embeddingService,
        ILogger<SemanticChunkingService> logger,
        WikiRagDbContext context)
    {
        _embeddingService = embeddingService;
        _logger = logger;
        _context = context;
        _markdownPipeline = new MarkdownPipelineBuilder()
            .UseAdvancedExtensions()
            .Build();
    }

    public List<DocumentChunk> ChunkDocument(Document document, ChunkingStrategy strategy, ChunkingOptions? options = null)
    {
        if (strategy == ChunkingStrategy.SemanticEmbedding)
        {
            var semanticOptions = new SemanticChunkingOptions();
            if (options != null)
            {
                semanticOptions.MaxChunkSize = options.MaxChunkSize;
                semanticOptions.PreserveMarkdownStructure = options.PreserveCodeBlocks && options.PreserveTables && options.PreserveLists;
            }
            
            return ChunkDocumentSemanticAsync(document, semanticOptions).GetAwaiter().GetResult();
        }

        // Fallback to basic chunking for other strategies - this would integrate with existing ChunkingService
        throw new NotSupportedException($"Strategy {strategy} should be handled by the base ChunkingService");
    }

    public async Task<List<DocumentChunk>> ChunkDocumentSemanticAsync(Document document, SemanticChunkingOptions options)
    {
        if (string.IsNullOrEmpty(document.Content))
        {
            return new List<DocumentChunk>();
        }

        var startTime = DateTime.UtcNow;
        _logger.LogInformation("Starting semantic chunking for document {DocumentId} with {ContentLength} characters", 
            document.Id, document.Content.Length);

        try
        {
            // Step 1: Parse markdown and extract structured content
            var markdownDocument = Markdown.Parse(document.Content, _markdownPipeline);
            var structuredContent = ExtractStructuredContent(markdownDocument, options);

            // Step 2: Split into sentences while preserving structure
            var sentences = SplitIntoSentences(structuredContent, options);

            // Step 3: Generate embeddings for sentence windows
            var embeddingWindows = await GenerateEmbeddingWindowsAsync(sentences, options);

            // Step 4: Identify semantic boundaries using similarity analysis
            var boundaries = IdentifySemanticBoundaries(embeddingWindows, options);

            // Step 5: Create chunks based on boundaries
            var chunks = CreateSemanticChunks(sentences, boundaries, document, options);

            var duration = DateTime.UtcNow - startTime;
            _logger.LogInformation("Completed semantic chunking for document {DocumentId}. Created {ChunkCount} chunks in {Duration}ms", 
                document.Id, chunks.Count, duration.TotalMilliseconds);

            return chunks;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error during semantic chunking for document {DocumentId}", document.Id);
            throw;
        }
    }

    public Task<List<Chunk>> CreateChunksAsync(Document document, ChunkingStrategy strategy, ChunkingOptions? options = null)
    {
        throw new NotSupportedException("Use ChunkDocumentSemanticAsync for semantic chunking or delegate to base service for other strategies");
    }

    private List<StructuredContent> ExtractStructuredContent(MarkdownDocument markdownDocument, SemanticChunkingOptions options)
    {
        var structuredContent = new List<StructuredContent>();
        var headerStack = new Stack<(int level, string text)>();

        foreach (var block in markdownDocument)
        {
            switch (block)
            {
                case HeadingBlock heading:
                    UpdateHeaderStack(headerStack, heading.Level, GetHeadingText(heading));
                    structuredContent.Add(new StructuredContent
                    {
                        Type = ContentType.Header,
                        Text = GetHeadingText(heading),
                        Level = heading.Level,
                        ParentHeaders = GetParentHeaders(headerStack),
                        PreserveStructure = options.PreserveMarkdownStructure
                    });
                    break;

                case CodeBlock codeBlock:
                    if (options.PreserveMarkdownStructure)
                    {
                        structuredContent.Add(new StructuredContent
                        {
                            Type = ContentType.CodeBlock,
                            Text = codeBlock.Lines.ToString(),
                            ParentHeaders = GetParentHeaders(headerStack),
                            PreserveStructure = true
                        });
                    }
                    break;

                case Table table:
                    if (options.PreserveMarkdownStructure)
                    {
                        structuredContent.Add(new StructuredContent
                        {
                            Type = ContentType.Table,
                            Text = RenderMarkdownBlock(table),
                            ParentHeaders = GetParentHeaders(headerStack),
                            PreserveStructure = true
                        });
                    }
                    break;

                case ListBlock list:
                    if (options.PreserveMarkdownStructure)
                    {
                        structuredContent.Add(new StructuredContent
                        {
                            Type = ContentType.List,
                            Text = RenderMarkdownBlock(list),
                            ParentHeaders = GetParentHeaders(headerStack),
                            PreserveStructure = true
                        });
                    }
                    break;

                case ParagraphBlock paragraph:
                    structuredContent.Add(new StructuredContent
                    {
                        Type = ContentType.Paragraph,
                        Text = RenderMarkdownBlock(paragraph),
                        ParentHeaders = GetParentHeaders(headerStack),
                        PreserveStructure = false
                    });
                    break;

                default:
                    structuredContent.Add(new StructuredContent
                    {
                        Type = ContentType.Other,
                        Text = RenderMarkdownBlock(block),
                        ParentHeaders = GetParentHeaders(headerStack),
                        PreserveStructure = false
                    });
                    break;
            }
        }

        return structuredContent;
    }

    private List<SentenceSegment> SplitIntoSentences(List<StructuredContent> structuredContent, SemanticChunkingOptions options)
    {
        var sentences = new List<SentenceSegment>();
        int sentenceIndex = 0;

        foreach (var content in structuredContent)
        {
            if (content.PreserveStructure)
            {
                // Keep structured content as single segments
                sentences.Add(new SentenceSegment
                {
                    Text = content.Text,
                    Index = sentenceIndex++,
                    ContentType = content.Type,
                    ParentHeaders = content.ParentHeaders,
                    IsStructured = true
                });
            }
            else
            {
                // Split paragraphs and other content into sentences
                var sentenceTexts = SplitTextIntoSentences(content.Text);
                foreach (var sentenceText in sentenceTexts)
                {
                    if (!string.IsNullOrWhiteSpace(sentenceText))
                    {
                        sentences.Add(new SentenceSegment
                        {
                            Text = sentenceText.Trim(),
                            Index = sentenceIndex++,
                            ContentType = content.Type,
                            ParentHeaders = content.ParentHeaders,
                            IsStructured = false
                        });
                    }
                }
            }
        }

        return sentences;
    }

    private async Task<List<EmbeddingWindow>> GenerateEmbeddingWindowsAsync(List<SentenceSegment> sentences, SemanticChunkingOptions options)
    {
        var windows = new List<EmbeddingWindow>();
        var windowTexts = new List<string>();

        // Create sliding windows
        for (int i = 0; i < sentences.Count; i++)
        {
            var windowSentences = new List<SentenceSegment>();
            
            // Collect sentences for this window
            for (int j = 0; j < options.SlidingWindowSize && i + j < sentences.Count; j++)
            {
                windowSentences.Add(sentences[i + j]);
            }

            if (windowSentences.Count > 0)
            {
                var windowText = string.Join(" ", windowSentences.Select(s => s.Text));
                windowTexts.Add(windowText);
                
                windows.Add(new EmbeddingWindow
                {
                    StartIndex = i,
                    EndIndex = i + windowSentences.Count - 1,
                    Sentences = windowSentences,
                    Text = windowText
                });
            }
        }

        // Generate embeddings in batches
        _logger.LogInformation("Generating embeddings for {WindowCount} windows", windows.Count);
        var embeddings = await _embeddingService.GenerateEmbeddingsAsync(windowTexts);

        for (int i = 0; i < windows.Count && i < embeddings.Count; i++)
        {
            // Convert ReadOnlyMemory<float> to float[] for compatibility
            windows[i].Embedding = embeddings[i].ToArray();
        }

        return windows;
    }

    private List<int> IdentifySemanticBoundaries(List<EmbeddingWindow> windows, SemanticChunkingOptions options)
    {
        var boundaries = new List<int> { 0 }; // Always start with first sentence

        for (int i = 1; i < windows.Count; i++)
        {
            var prevWindow = windows[i - 1];
            var currentWindow = windows[i];

            if (prevWindow.Embedding != null && currentWindow.Embedding != null)
            {
                var similarity = CalculateCosineSimilarity(prevWindow.Embedding, currentWindow.Embedding);
                
                // If similarity drops below threshold, create a boundary
                if (similarity < options.SimilarityThreshold)
                {
                    boundaries.Add(currentWindow.StartIndex);
                    _logger.LogDebug("Semantic boundary detected at sentence {Index} with similarity {Similarity:F3}", 
                        currentWindow.StartIndex, similarity);
                }
            }
        }

        boundaries.Add(windows.Count > 0 ? windows.Last().EndIndex + 1 : 0); // Always end with last sentence
        return boundaries.Distinct().OrderBy(x => x).ToList();
    }

    private List<DocumentChunk> CreateSemanticChunks(
        List<SentenceSegment> sentences, 
        List<int> boundaries, 
        Document document, 
        SemanticChunkingOptions options)
    {
        var chunks = new List<DocumentChunk>();
        int chunkIndex = 0;

        for (int i = 0; i < boundaries.Count - 1; i++)
        {
            var startIndex = boundaries[i];
            var endIndex = boundaries[i + 1];
            
            var chunkSentences = sentences.Skip(startIndex).Take(endIndex - startIndex).ToList();
            if (chunkSentences.Count == 0) continue;

            var chunkText = string.Join(" ", chunkSentences.Select(s => s.Text));
            
            // Ensure chunk size constraints
            if (chunkText.Length < options.MinChunkSize && i < boundaries.Count - 2)
            {
                // Merge with next chunk if too small (except for last chunk)
                continue;
            }

            if (chunkText.Length > options.MaxChunkSize)
            {
                // Split large chunks
                var subChunks = SplitLargeChunk(chunkSentences, options);
                foreach (var subChunk in subChunks)
                {
                    chunks.Add(CreateDocumentChunk(subChunk, chunkIndex++, document, chunkSentences.First().ParentHeaders));
                }
            }
            else
            {
                chunks.Add(CreateDocumentChunk(chunkText, chunkIndex++, document, chunkSentences.First().ParentHeaders));
            }
        }

        return chunks;
    }

    private List<string> SplitLargeChunk(List<SentenceSegment> sentences, SemanticChunkingOptions options)
    {
        var chunks = new List<string>();
        var currentChunk = new StringBuilder();

        foreach (var sentence in sentences)
        {
            if (currentChunk.Length + sentence.Text.Length > options.MaxChunkSize && currentChunk.Length > 0)
            {
                chunks.Add(currentChunk.ToString().Trim());
                currentChunk.Clear();
            }
            
            currentChunk.AppendLine(sentence.Text);
        }

        if (currentChunk.Length > 0)
        {
            chunks.Add(currentChunk.ToString().Trim());
        }

        return chunks;
    }

    private DocumentChunk CreateDocumentChunk(string content, int chunkIndex, Document document, List<string> parentHeaders, int startPosition = 0)
    {
        return new DocumentChunk
        {
            Content = content,
            ChunkIndex = chunkIndex,
            StartPosition = startPosition,
            EndPosition = startPosition + content.Length,
            Metadata = new ChunkMetadata
            {
                SourceDocumentId = document.Id.ToString(),
                SourceDocumentTitle = document.Title,
                ChunkIndex = chunkIndex,
                ParentHeaders = parentHeaders,
                ContentCategory = "semantic",
                AdditionalMetadata = new Dictionary<string, string>
                {
                    ["chunkingStrategy"] = "SemanticEmbedding",
                    ["chunkLength"] = content.Length.ToString(),
                    ["createdAt"] = DateTime.UtcNow.ToString("O")
                }
            }
        };
    }

    private static float CalculateCosineSimilarity(float[] vector1, float[] vector2)
    {
        if (vector1.Length != vector2.Length)
            throw new ArgumentException("Vectors must have the same length");

        float dotProduct = 0f;
        float magnitude1 = 0f;
        float magnitude2 = 0f;

        for (int i = 0; i < vector1.Length; i++)
        {
            dotProduct += vector1[i] * vector2[i];
            magnitude1 += vector1[i] * vector1[i];
            magnitude2 += vector2[i] * vector2[i];
        }

        magnitude1 = (float)Math.Sqrt(magnitude1);
        magnitude2 = (float)Math.Sqrt(magnitude2);

        if (magnitude1 == 0f || magnitude2 == 0f)
            return 0f;

        return dotProduct / (magnitude1 * magnitude2);
    }

    private List<string> SplitTextIntoSentences(string text)
    {
        // Enhanced sentence splitting that handles common edge cases
        var sentences = new List<string>();
        
        // Regex pattern for sentence boundaries
        var sentencePattern = @"(?<=[.!?])\s+(?=[A-Z])";
        var parts = Regex.Split(text, sentencePattern);
        
        foreach (var part in parts)
        {
            if (!string.IsNullOrWhiteSpace(part))
            {
                sentences.Add(part.Trim());
            }
        }

        return sentences;
    }

    private static void UpdateHeaderStack(Stack<(int level, string text)> headerStack, int level, string text)
    {
        // Remove headers at the same or deeper level
        while (headerStack.Count > 0 && headerStack.Peek().level >= level)
        {
            headerStack.Pop();
        }
        
        headerStack.Push((level, text));
    }

    private static List<string> GetParentHeaders(Stack<(int level, string text)> headerStack)
    {
        return headerStack.Reverse().Select(h => h.text).ToList();
    }

    private static string GetHeadingText(HeadingBlock heading)
    {
        return heading.Inline?.FirstChild?.ToString() ?? string.Empty;
    }

    private static string RenderMarkdownBlock(Block block)
    {
        using var writer = new StringWriter();
        var renderer = new Markdig.Renderers.HtmlRenderer(writer);
        renderer.Render(block);
        return writer.ToString();
    }
}

// Supporting classes
public class StructuredContent
{
    public ContentType Type { get; set; }
    public string Text { get; set; } = string.Empty;
    public int Level { get; set; }
    public List<string> ParentHeaders { get; set; } = new();
    public bool PreserveStructure { get; set; }
}

public class SentenceSegment
{
    public string Text { get; set; } = string.Empty;
    public int Index { get; set; }
    public ContentType ContentType { get; set; }
    public List<string> ParentHeaders { get; set; } = new();
    public bool IsStructured { get; set; }
}

public class EmbeddingWindow
{
    public int StartIndex { get; set; }
    public int EndIndex { get; set; }
    public List<SentenceSegment> Sentences { get; set; } = new();
    public string Text { get; set; } = string.Empty;
    public float[]? Embedding { get; set; }
}

public enum ContentType
{
    Header,
    Paragraph,
    CodeBlock,
    Table,
    List,
    Other
}
