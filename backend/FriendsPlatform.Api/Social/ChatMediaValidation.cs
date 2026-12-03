using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace FriendsPlatform.Api.Social;

internal sealed class ChatMediaPolicy(IConfiguration config)
{
    private readonly long storageBudget = config.GetValue<long>("Database:StorageBudgetBytes");
    private readonly long global = config.GetValue<long>("Media:GlobalBytes", 100_000_000);
    private readonly long perAccount = config.GetValue<long>("Media:AccountBytes", 20_000_000);
    private readonly SemaphoreSlim validation = new(1, 1);

    public long StorageBudget => storageBudget;
    public long GlobalLimit => Math.Clamp(global, 10_000_000, 200_000_000);
    public long AccountLimit => Math.Clamp(perAccount, 10_000_000, GlobalLimit);
    public bool Enabled => config.GetValue<bool>("Media:Enabled") && StorageBudget >= GlobalLimit + 100_000_000;
    public int RetentionHours => Math.Clamp(config.GetValue("Media:RetentionHours", 48), 1, 168);
    public bool TryEnter() => validation.Wait(0);
    public void Exit() => validation.Release();
    public string Encoder => config["Media:FfmpegPath"] ?? "ffmpeg";
    public string Inspector => config["Media:FfprobePath"] ?? "ffprobe";

    public static int Limit(string? kind) => kind switch
    {
        "photo" => 1_000_000, "audio" => 2_000_000, "video" => 10_000_000, _ => 0
    };
}

internal sealed record ValidatedMedia(byte[] Bytes, string ContentType);
internal sealed class MediaInputException(string message) : Exception(message);

internal static class ChatMediaValidation
{
    private const string AllocationLimit = "67108864";

    internal static async Task<ValidatedMedia> ReadAsync(
        ChatMediaPolicy policy, string kind, int expectedBytes, Stream body, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var validate = timeout.Token;
        var bytes = new byte[expectedBytes];
        await body.ReadExactlyAsync(bytes, validate);
        if (await body.ReadAsync(new byte[1], validate) != 0)
            throw new MediaInputException("The upload is larger than the reservation.");

        var (demuxer, container) = Detect(kind, bytes);
        timeout.CancelAfter(TimeSpan.FromSeconds(kind == "photo" ? 8 : 25));
        var folder = Directory.CreateTempSubdirectory("fcm-chat-");
        try
        {
            var source = Path.Combine(folder.FullName, "input");
            var target = Path.Combine(folder.FullName, "output");
            await File.WriteAllBytesAsync(source, bytes, validate);
            var prefix = new[] { "-v", "error", "-protocol_whitelist", "file,pipe", "-max_alloc", AllocationLimit,
                "-f", demuxer };
            var probe = await RunAsync(policy.Inspector, [.. prefix, "-show_entries",
                "format=duration:stream=codec_type,codec_name,width,height,avg_frame_rate", "-of", "json", source], validate);
            using var metadata = JsonDocument.Parse(probe);
            if (!metadata.RootElement.TryGetProperty("streams", out var inspected) || inspected.ValueKind != JsonValueKind.Array)
                throw new MediaInputException("The attachment has no readable media stream.");
            var streams = inspected.EnumerateArray().ToArray();
            var video = streams.Where(stream => Field(stream, "codec_type") == "video").ToArray();
            var audio = streams.Where(stream => Field(stream, "codec_type") == "audio").ToArray();
            if (streams.Length != video.Length + audio.Length ||
                kind == "audio" && (video.Length != 0 || audio.Length != 1) ||
                kind != "audio" && (video.Length != 1 || audio.Length > (kind == "photo" ? 0 : 1)))
                throw new MediaInputException("The upload contains unexpected media streams.");
            if (audio.Any(stream => Field(stream, "codec_name") is not ("opus" or "aac")))
                throw new MediaInputException("This audio encoding is unsupported.");

            var maximumEdge = kind == "photo" ? 1920 : 1280;
            if (video.Any(stream => Number(stream, "width") is < 1 || Number(stream, "width") > maximumEdge ||
                    Number(stream, "height") is < 1 || Number(stream, "height") > maximumEdge ||
                    Field(stream, "codec_name") is not ("mjpeg" or "h264" or "vp8" or "vp9") ||
                    kind == "video" && FrameRate(stream) > 60))
                throw new MediaInputException("Use a supported encoding at a smaller recording resolution.");

            string[] input = ["-nostdin", "-hide_banner", "-xerror", "-err_detect", "explode", "-threads", "1", .. prefix, "-i", source];
            if (kind == "photo")
            {
                await RunAsync(policy.Encoder, [.. input, "-map", "0:v:0", "-map_metadata", "-1",
                    "-map_chapters", "-1", "-frames:v", "1", "-threads", "1", "-q:v", "5", "-f", "mjpeg", target], validate);
            }
            else
            {
                var maximumSeconds = kind == "audio" ? 120 : 60;
                var statedDuration = metadata.RootElement.TryGetProperty("format", out var format) &&
                    double.TryParse(Field(format, "duration"), NumberStyles.Float, CultureInfo.InvariantCulture, out var duration) ? duration : 0;
                if (statedDuration > maximumSeconds)
                    throw new MediaInputException($"Recording exceeds {maximumSeconds} seconds.");
                var limit = (maximumSeconds + 1).ToString(CultureInfo.InvariantCulture);
                var progress = await RunAsync(policy.Encoder, [.. input, "-map", "0", "-t", limit, "-progress", "pipe:1",
                    "-nostats", "-threads", "1", "-f", "null", "-"], validate);
                var verified = progress.Split('\n')
                    .Where(line => line.StartsWith("out_time_us=", StringComparison.Ordinal))
                    .Select(line => long.TryParse(line.AsSpan(12).Trim(), CultureInfo.InvariantCulture, out long value) ? value : 0)
                    .DefaultIfEmpty(0).Max();
                if (verified <= 0 || verified > maximumSeconds * 1_000_000L)
                    throw new MediaInputException($"Recording must have a measurable duration of at most {maximumSeconds} seconds.");
                await RunAsync(policy.Encoder, [.. input, "-map", "0", "-map_metadata", "-1", "-map_chapters", "-1",
                    "-c", "copy", "-f", container, target], validate);
            }
            var result = new FileInfo(target);
            if (!result.Exists || result.Length < 1 || result.Length > ChatMediaPolicy.Limit(kind))
                throw new MediaInputException("Prepare a smaller attachment and try again.");
            return new(await File.ReadAllBytesAsync(target, validate),
                kind == "photo" ? "image/jpeg" : $"{kind}/{(container == "webm" ? "webm" : "mp4")}");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static (string Demuxer, string Container) Detect(string kind, ReadOnlySpan<byte> bytes)
    {
        if (kind == "photo" && bytes.StartsWith(new byte[] { 0xff, 0xd8, 0xff }))
            return ("mjpeg", "mjpeg");
        if (kind is "audio" or "video" && bytes.StartsWith(new byte[] { 0x1a, 0x45, 0xdf, 0xa3 }))
            return ("matroska", "webm");
        if (kind is "audio" or "video" && bytes.Length >= 12 && bytes[4..8].SequenceEqual("ftyp"u8))
            return ("mov", "mp4");
        throw new MediaInputException("Upload a supported photo or an in-app recording.");
    }

    private static string? Field(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int Number(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.TryGetInt32(out int number) ? number : 0;

    private static double FrameRate(JsonElement stream)
    {
        var rate = Field(stream, "avg_frame_rate")?.Split('/');
        return rate?.Length == 2 && int.TryParse(rate[0], out var frames) && int.TryParse(rate[1], out var seconds) && seconds > 0
            ? (double)frames / seconds : 0;
    }

    private static async Task<string> RunAsync(string executable, string[] args, CancellationToken ct)
    {
        var start = new ProcessStartInfo(executable)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true
        };
        foreach (var argument in args) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start media validation.");
        var output = ReadOutput(process.StandardOutput, ct);
        var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, ct);
        try
        {
            var exited = process.WaitForExitAsync(ct);
            if (await Task.WhenAny(exited, output) == output)
                await output;
            await exited;
            await errors;
            var result = await output;
            if (process.ExitCode != 0)
                throw new MediaInputException("The attachment could not be decoded safely.");
            return result;
        }
        catch
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None);
            throw;
        }
    }

    private static async Task<string> ReadOutput(StreamReader reader, CancellationToken ct)
    {
        var chunk = new char[2048];
        var output = new StringBuilder();
        int length;
        while ((length = await reader.ReadAsync(chunk.AsMemory(), ct)) > 0)
        {
            if (output.Length + length > 60_000)
                throw new MediaInputException("The attachment has too much media metadata.");
            output.Append(chunk, 0, length);
        }
        return output.ToString();
    }
}
