namespace ChapGiti.Application.Abstractions;

public interface IPrintingReport
{
    Task<byte[]> Render(IReadOnlyList<Dictionary<string,object?>> orders, DateTimeOffset generatedAt, CancellationToken cancellation);
}
