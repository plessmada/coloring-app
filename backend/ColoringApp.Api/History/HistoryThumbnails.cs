using ColoringApp.Api.Integrations;

namespace ColoringApp.Api.History;

internal sealed class HistoryThumbnails(PrivateGenerationFiles files) : IDisposable
{
    private readonly SemaphoreSlim slots = new(2);

    public async Task<byte[]?> CreateAsync(Guid imageKey, CancellationToken cancellationToken)
    {
        await slots.WaitAsync(cancellationToken);
        try
        {
            await using var original = files.OpenImage(imageKey);
            if (original is null || original.Length is <= 0 or > ColoringPagePng.ByteLimit)
            {
                return null;
            }

            var png = new byte[(int)original.Length];
            await original.ReadExactlyAsync(png, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return ColoringPagePng.CreateThumbnail(png, cancellationToken);
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or InvalidDataException)
        {
            return null;
        }
        finally
        {
            slots.Release();
        }
    }

    public void Dispose() => slots.Dispose();
}
