using System.Text.Json;

namespace SoulLink;

public sealed class PlayerReleaseClient(HttpClient http, Uri origin, string trustedPublicKey, Version installed, TimeSpan? transferIdleTimeout = null)
{
    public async Task<PlayerUpdateManifest?> CheckAsync(CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync(this.Url("manifest.json"), HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        byte[] content = new byte[PlayerUpdateManifest.MaximumManifestBytes + 1];
        int read = await stream.ReadAtLeastAsync(content, content.Length, false, cancellationToken);
        if (read == content.Length) throw new InvalidDataException("Die Update-Metadaten sind zu groß.");
        var manifest = JsonSerializer.Deserialize<PlayerUpdateManifest>(content.AsSpan(0, read), Protocol.Json)
            ?? throw new InvalidDataException("Die Update-Metadaten fehlen.");
        return manifest.Verify(trustedPublicKey) > installed ? manifest : null;
    }

    public async Task DownloadAsync(PlayerUpdateManifest manifest, Stream destination, CancellationToken cancellationToken, IProgress<int>? progress = null)
    {
        if (manifest.Verify(trustedPublicKey) <= installed) throw new InvalidDataException("Die Update-Version ist nicht neuer.");
        using var response = await http.GetAsync(this.Url(PlayerUpdateManifest.FileName(manifest.Version)),
            HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is long length && length != manifest.Size)
            throw new InvalidDataException("Die Größe des Updates stimmt nicht.");
        using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        TimeSpan readTimeout = transferIdleTimeout ?? TimeSpan.FromSeconds(45);
        byte[] buffer = new byte[128 * 1024];
        long total = 0;
        int lastPercent = 0;
        while (true)
        {
            idle.CancelAfter(readTimeout);
            int read;
            try
            {
                read = await source.ReadAsync(buffer, idle.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (idle.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                throw new IOException("Beim Download sind keine weiteren Updatedaten angekommen. Starte den Download erneut.");
            }
            idle.CancelAfter(Timeout.InfiniteTimeSpan);
            if (read == 0) break;
            total += read;
            if (total > manifest.Size) throw new InvalidDataException("Die Größe des Updates stimmt nicht.");
            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            int percent = (int)(100 * total / manifest.Size);
            if (percent > lastPercent)
            {
                progress?.Report(percent);
                lastPercent = percent;
            }
        }
        await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
        await manifest.VerifyFileAsync(destination, cancellationToken).ConfigureAwait(false);
    }

    private Uri Url(string file)
    {
        if (!origin.IsAbsoluteUri || origin.Scheme != Uri.UriSchemeHttps || origin.AbsolutePath != "/" ||
            origin.UserInfo.Length != 0 || origin.Query.Length != 0 || origin.Fragment.Length != 0)
            throw new InvalidDataException("Die Update-Adresse muss eine HTTPS-Serveradresse sein.");
        return new Uri(origin, $"/api/soullink/player-update/{file}");
    }
}
