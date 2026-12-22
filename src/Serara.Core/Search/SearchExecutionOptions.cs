namespace Serara.Search;

public sealed record SearchExecutionOptions
{
    public int MaxSearchResults { get; set; } = 50;
    public int NumConcurrentSearchOperations { get; set; } = 4;
    public int QueueCapacityMultiplier { get; set; } = 2;
}
