using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using Orpheus.Services;

namespace Orpheus.Voice;

/// <summary>
/// The two speech models and the voices. They're downloaded from Hugging Face the first time you ask for them (nothing about
/// you is sent), pinned to one exact version and checked against a SHA-256 before use, and kept in %LOCALAPPDATA%\Orpheus\voice.
/// Speaking: Phonon 31M (Gradium, Apache 2.0). Listening: Parakeet TDT 0.6B v2 (NVIDIA, CC BY 4.0; ONNX conversion by istupakov).
/// </summary>
public static class VoiceModels
{
    public sealed record VoiceInfo(string Name, string About, string File, string Sha);

    public static readonly IReadOnlyList<VoiceInfo> Voices =
    [
        new("Maeve", "clear, even", "6PWnV0Nq4wu7RVBT", "56494ee67d533ad227ff0dfd0b1c13ff5aa91f1ad6e596e66c2986ba3005e844"),
        new("Imogen", "friendly", "gDT1nz7Ie36ZhL-C", "1980ab3c35fa98a25b5f3b5e643fd852e14ca8a12a4a26b06aaf1abf2a8c68b1"),
        new("Tilly", "warm", "4rdlkbxRv4m3UQTW", "1825368996affd46d115dc77a8e3b0b07dbc375e86109f8e3db44897d842c079"),
        new("Bryony", "relaxed", "gfP44RlHwr2kEwk7", "bcc207a73b7885e45b49ab633d3377a10158292e3a7cef9cd6764ad107f1cb9b"),
        new("Pippa", "upbeat", "uem82D50GRv2Dwma", "d41a8f01d6e33450f1ce062d332914da10beee99e585dab531750706f187c48a"),
        new("Lottie", "young adult", "m9MxpY6IUGXtWp76", "a906ebf17e43fded12b3d6bd077abb2df33bc86eff51c1beeb82e5d416527db3"),
        new("Freya", "light, young adult", "GgfEkEJtxZR7gnpy", "eb3cd47418349e618408c16bea7153988b3ad04b41a6033039dd474a9a4dcd23"),
        new("Elodie-Rose", "bright, young adult", "y9bQqIDnyxwqK01t", "21eade9d83b2e66b9364e1b6cd999a3a6704c000a71f27f34e05ace5cdfd58bb"),
        new("Edwin", "firm, deeper", "zUCxzrOrugTSis03", "ff1d0735b8b45710462b1d1f846da040f970c6eb62c7c2f36dbfb8e5bde74f1e"),
        new("Hugh", "soft, deeper", "YyKcxPG7iIgS3jsK", "3169d74b47a54d1eb15e4c243f56393abe9fe90c7e1c308ecf96ee67618b152a"),
        new("Spencer", "patient, deeper", "JOW0vchyswkQUMDS", "cc9ac1107b0ffce282374a19beb7bfa95847724e6b7afbac991b4ae4277d5e6d"),
        new("Reuben", "upbeat, deeper", "CF0NgaMwHMMrHZn0", "dc537478eaadc1a5257fcda2e3501ab81e14c111a5d95a5838f350db2afd0f1a"),
        new("Toby", "even, deeper", "dME3IWyZBvmh1n1q", "09ab315c7f4b72b4d71e66cb756184cedfb1f14d222d096e115bf95bfe7b29dc"),
        new("Alfie", "young adult, deeper", "X6NceqF285Gr04gb", "4de75497fff3030168e8aa6dca23ffeb332b1bc8c25d0bf3507ceadac953ae9c"),
        new("Teddy", "light, deeper", "Zn7g6NxLqXlJb7Qi", "baea0ea9506f3237a5ebfc61afb7c72dbd189c5603b199ef42fbb00dbda379e0"),
    ];

    sealed record Part(string Path, string Url, string Sha, long Bytes);

    const string Phonon = "https://huggingface.co/gradium/phonon-31m-en/resolve/92741c5b07d085ff840e26fea8ce43110b87852f/";
    const string VoicesUrl = "https://huggingface.co/gradium/phonon-voices/resolve/48cc4f312168a83651a71485b58640f09ad4bc36/voices/";
    const string Parakeet = "https://huggingface.co/istupakov/parakeet-tdt-0.6b-v2-onnx/resolve/41d4fb3bd557d47b9d48e0af8160f2fe7d3c05b9/";

    static readonly Part[] Say =
    [
        new("phonon/config.json", Phonon + "config.json", "b5d0f88353638370d94035b7d73d7d6577c0554d78f8d7ecfd40490aae39ae85", 4634),
        new("phonon/tokenizer.json", Phonon + "tokenizer.json", "691a00068fa7b989f2f3e5ae5daa2d1a5bb319f2d5360deafcfb19a8bb6e7936", 277967),
        new("phonon/model.q8.gguf", Phonon + "model.q8.gguf", "a7d9aad2cd6dc66473f24a08bc6d2939030ef4d751ef82349361fbef3272dbae", 64512352),
    ];

    static readonly Part[] Hear =
    [
        new("parakeet/config.json", Parakeet + "config.json", "eaab520009b972fb278a2ecdadb80661031aac7d14cda8b23b6a89eefe1ddd1c", 221),
        new("parakeet/vocab.txt", Parakeet + "vocab.txt", "ec182b70dd42113aff6c5372c75cac58c952443eb22322f57bbd7f53977d497d", 9384),
        new("parakeet/nemo128.onnx", Parakeet + "nemo128.onnx", "52a876971ab68a567d3654ae5790234601146ca2808381204e00fdc5b99a3c07", 138778),
        new("parakeet/decoder_joint-model.int8.onnx", Parakeet + "decoder_joint-model.int8.onnx", "17de74bc12c87e81556d22d811a836cdab8ff271ea4aedb66c8122422e692804", 16218774),
        new("parakeet/encoder-model.int8.onnx", Parakeet + "encoder-model.int8.onnx", "cae99be49f7c3534ca5325aa268a824cea7892041683d52e2827d6797b1da93f", 636386400),
    ];

    static Part VoicePart(VoiceInfo v) => new($"voices/{v.File}.safetensors", VoicesUrl + v.File + ".safetensors", v.Sha, 256136);

    public static string Folder => Path.Combine(ConfigService.LocalDataDir, "voice");
    static string Full(Part p) => Path.Combine(Folder, p.Path.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>"say" needs the speech model and the chosen voice; "hear" the dictation model.</summary>
    static IEnumerable<Part> Parts(string what) => what == "hear" ? Hear : Say.Append(VoicePart(Chosen));

    public static VoiceInfo Chosen => Voices.FirstOrDefault(v => v.Name == ConfigService.Current.Voice.Voice) ?? Voices[0];
    public static string VoiceFile(VoiceInfo v) => Full(VoicePart(v));

    /// <summary>Files are only put in place once their hash matched, so the right size means they're ready.</summary>
    static bool Have(Part p) { var f = new FileInfo(Full(p)); return f.Exists && f.Length == p.Bytes; }

    public static bool Ready(string what) => (what == "hear" ? Hear : Say).All(Have);
    public static int DownloadMb(string what) => (int)Math.Ceiling(Parts(what).Where(p => !Have(p)).Sum(p => p.Bytes) / 1e6);

    static readonly HttpClient Http = MakeHttp();
    static HttpClient MakeHttp()
    {
        var h = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("Orpheus/1.0");
        return h;
    }

    /// <summary>Downloads whatever is missing. Reports 0 to 1. Throws if a file can't be fetched or isn't the one expected.</summary>
    public static async Task Download(string what, Action<double> progress, CancellationToken ct)
    {
        var parts = Parts(what).Where(p => !Have(p)).ToList();
        double total = Math.Max(1, parts.Sum(p => p.Bytes)), done = 0;
        foreach (var p in parts)
        {
            var path = Full(p);
            var tmp = path + ".part";
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            try
            {
                using var resp = await Http.GetAsync(p.Url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                resp.EnsureSuccessStatusCode();
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                await using (var to = File.Create(tmp))
                await using (var from = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
                {
                    var buf = new byte[1 << 17];
                    long got = 0;
                    while (true)
                    {
                        // A connection that goes quiet for half a minute has failed.
                        using var quiet = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        quiet.CancelAfter(TimeSpan.FromSeconds(30));
                        int n = await from.ReadAsync(buf, quiet.Token).ConfigureAwait(false);
                        if (n == 0) break;
                        if ((got += n) > p.Bytes) throw new InvalidDataException("The download was bigger than it should be.");
                        sha.AppendData(buf, 0, n);
                        await to.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                        progress((done + got) / total);
                    }
                }
                if (!Convert.ToHexStringLower(sha.GetHashAndReset()).Equals(p.Sha, StringComparison.Ordinal))
                    throw new InvalidDataException("The download wasn't the file Orpheus expected, so it wasn't kept.");
                File.Move(tmp, path, true);
                done += p.Bytes;
            }
            finally { try { File.Delete(tmp); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
        }
    }
}
