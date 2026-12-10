using Npgsql;

namespace EFootwear.DAL.AskAi;

/// <summary>
/// The connection pool of the read-only Ask AI login (a wrapper, so it is never mistaken for the application's own pool). Null when
/// ConnectionStrings:AskAiReader is not set.
/// </summary>
public sealed class AskAiReaderDataSource(NpgsqlDataSource? dataSource) : IAsyncDisposable
{
    public NpgsqlDataSource? DataSource { get; } = dataSource;

    public ValueTask DisposeAsync() => DataSource?.DisposeAsync() ?? ValueTask.CompletedTask;
}
