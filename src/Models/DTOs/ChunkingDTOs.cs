using WikiRAG.Services;

namespace WikiRAG.Models.DTOs;

public class ChunkingRequest
{
    public ChunkingStrategy Strategy { get; set; } = ChunkingStrategy.HeaderBased;
    public int? MaxChunkSize { get; set; }
    public int? OverlapPercentage { get; set; }
    public bool? PreserveCodeBlocks { get; set; }
    public bool? PreserveTables { get; set; }
    public bool? PreserveLists { get; set; }
    
    // Semantic chunking specific parameters
    public float? SimilarityThreshold { get; set; }
    public int? MinChunkSize { get; set; }
    public int? SlidingWindowSize { get; set; }
    public bool? EnableParallelProcessing { get; set; }
}

public class ChunkingResponse
{
    public bool Success { get; set; }
    public int ChunkCount { get; set; }
    public string Strategy { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
}

public class ChunkDetailsResponse
{
    public int DocumentId { get; set; }
    public string DocumentTitle { get; set; } = string.Empty;
    public int TotalChunks { get; set; }
    public List<ChunkDetail> Chunks { get; set; } = new();
}

public class ChunkDetail
{
    public int Id { get; set; }
    public int ChunkIndex { get; set; }
    public string Content { get; set; } = string.Empty;
    public int ContentLength { get; set; }
    public string? Metadata { get; set; }
}

public class ChunkPreviewResponse
{
    public int DocumentId { get; set; }
    public string DocumentTitle { get; set; } = string.Empty;
    public string Strategy { get; set; } = string.Empty;
    public int TotalChunks { get; set; }
    public List<ChunkPreview> ChunkPreviews { get; set; } = new();
}

public class ChunkPreview
{
    public int ChunkIndex { get; set; }
    public string Content { get; set; } = string.Empty;
    public int ContentLength { get; set; }
    public List<string> ParentHeaders { get; set; } = new();
    public string ContentCategory { get; set; } = string.Empty;
}

public class ChunkingTestResponse
{
    public bool Success { get; set; }
    public string? Message { get; set; }
    public int TotalChunks { get; set; }
    public List<ChunkInfo> Chunks { get; set; } = new();
    public DocumentInfo? TestDocument { get; set; }
}

public class ChunkInfo
{
    public int ChunkIndex { get; set; }
    public string Content { get; set; } = string.Empty;
    public int StartPosition { get; set; }
    public int EndPosition { get; set; }
    public int ContentLength { get; set; }
    public Dictionary<string, object> Metadata { get; set; } = new();
}

public class DocumentInfo
{
    public string Title { get; set; } = string.Empty;
    public int ContentLength { get; set; }
    public int TotalCharacters { get; set; }
    public int TotalLines { get; set; }
}
