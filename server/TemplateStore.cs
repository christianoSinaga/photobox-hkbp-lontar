using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;

/// <param name="Cut">
/// Cara lubang dibuat di PNG: "dark" = hanya piksel hitam di dalam kotak yang dijadikan transparan
/// (kotak hitam dari Canva), "rect" = seluruh kotak dikosongkan. Hanya dipakai halaman designer.
/// </param>
/// <param name="Radius">Sudut membulat (piksel) untuk Cut "rect".</param>
record TemplateSlot(int X, int Y, int W, int H, string? Cut = null, int Radius = 0);

/// <param name="Mode">"auto" = lubang dideteksi sistem, "manual" = diatur sendiri oleh designer.</param>
/// <param name="Active">Tampil di photobox dan editor tamu.</param>
record CustomTemplate(
    string Id,
    string Name,
    int Width,
    int Height,
    List<TemplateSlot> Slots,
    string Mode,
    bool Active,
    DateTime CreatedAt,
    DateTime UpdatedAt);

/// <summary>Data dari halaman designer (field "meta" pada form upload).</summary>
record TemplateMeta(string? Name, List<TemplateSlot>? Slots, string? Mode, bool Active);

/// <summary>
/// Template bingkai buatan designer (halaman /designer). Disimpan di {StorageDir}/templates/:
/// {id}.png (bingkai dengan lubang transparan, dipakai photobox), {id}.source.png (PNG asli dari designer,
/// untuk diedit ulang), dan {id}.json (nama, slot, status). Id memakai format dan validasi yang sama dengan id foto.
/// </summary>
sealed class TemplateStore
{
    public const int MaxSlots = 8; // satu sesi mengambil 8 foto
    public const long MaxPngBytes = 15 * 1024 * 1024;
    public const int MaxSide = 6000;
    public const int MaxNameLength = 60;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerOptions.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly string _dir;
    private readonly ILogger _logger;
    private readonly ConcurrentDictionary<string, CustomTemplate> _templates = new();
    private readonly Lock _writeLock = new();

    public TemplateStore(string storageDir, ILogger logger)
    {
        _dir = Path.Combine(storageDir, "templates");
        _logger = logger;
        Directory.CreateDirectory(_dir);
        foreach (var file in Directory.EnumerateFiles(_dir, "*.json"))
        {
            try
            {
                var t = JsonSerializer.Deserialize<CustomTemplate>(File.ReadAllText(file), Json);
                if (t is null || !PhotoIds.IsValid(t.Id) || Path.GetFileNameWithoutExtension(file) != t.Id
                    || Validate(t.Name, t.Slots, t.Mode, t.Width, t.Height) is not null || !File.Exists(FramePath(t.Id)))
                {
                    _logger.LogWarning("Template {File} dilewati (tidak valid atau PNG-nya hilang).", file);
                    continue;
                }
                _templates[t.Id] = t;
            }
            catch (Exception e) when (e is IOException or JsonException)
            {
                _logger.LogWarning("Template {File} gagal dibaca: {Message}", file, e.Message);
            }
        }
    }

    public string FramePath(string id) => Path.Combine(_dir, $"{id}.png");
    public string SourcePath(string id) => Path.Combine(_dir, $"{id}.source.png");
    private string MetaPath(string id) => Path.Combine(_dir, $"{id}.json");

    public IReadOnlyList<CustomTemplate> List() =>
        _templates.Values.OrderBy(t => t.CreatedAt).ThenBy(t => t.Id, StringComparer.Ordinal).ToList();

    public CustomTemplate? Get(string id) => PhotoIds.IsValid(id) && _templates.TryGetValue(id, out var t) ? t : null;

    /// <summary>
    /// Buat template baru (id null) atau perbarui yang ada. frame wajib; source boleh null saat memperbarui
    /// (PNG asli tidak berubah). Mengembalikan pesan error untuk designer, atau template yang tersimpan.
    /// </summary>
    public (CustomTemplate? Template, string? Error) Save(string? id, TemplateMeta meta, byte[] frame, byte[]? source)
    {
        var frameInfo = ReadPngHeader(frame);
        if (frameInfo is null) return (null, "File bingkai bukan PNG yang valid.");
        var (width, height, hasAlpha) = frameInfo.Value;
        if (width > MaxSide || height > MaxSide) return (null, $"Ukuran gambar maksimal {MaxSide}×{MaxSide} piksel.");
        if (!hasAlpha) return (null, "PNG bingkai harus punya transparansi.");

        if (source is not null)
        {
            var sourceInfo = ReadPngHeader(source);
            if (sourceInfo is null) return (null, "File asli bukan PNG yang valid.");
            if (sourceInfo.Value.Width != width || sourceInfo.Value.Height != height)
                return (null, "Ukuran PNG asli dan PNG bingkai berbeda.");
        }

        var name = meta.Name?.Trim() ?? "";
        var mode = meta.Mode ?? "manual";
        var slots = meta.Slots ?? [];
        if (Validate(name, slots, mode, width, height) is { } error) return (null, error);

        lock (_writeLock)
        {
            var now = DateTime.UtcNow;
            CustomTemplate template;
            if (id is null)
            {
                if (source is null) return (null, "PNG asli wajib dikirim untuk template baru.");
                do id = PhotoIds.New(); while (_templates.ContainsKey(id));
                template = new CustomTemplate(id, name, width, height, slots, mode, meta.Active, now, now);
            }
            else
            {
                if (Get(id) is not { } existing) return (null, null);
                if (source is null && ReadPngHeader(File.ReadAllBytes(SourcePath(id))) is { } src
                    && (src.Width != width || src.Height != height))
                    return (null, "Ukuran PNG bingkai berbeda dari PNG asli.");
                template = existing with
                {
                    Name = name, Width = width, Height = height, Slots = slots, Mode = mode, Active = meta.Active,
                    UpdatedAt = now,
                };
            }

            if (source is not null) WriteAtomic(SourcePath(id), source);
            WriteAtomic(FramePath(id), frame);
            WriteAtomic(MetaPath(id), JsonSerializer.SerializeToUtf8Bytes(template, Json));
            _templates[id] = template;
            return (template, null);
        }
    }

    public CustomTemplate? SetActive(string id, bool active)
    {
        lock (_writeLock)
        {
            if (Get(id) is not { } existing) return null;
            var template = existing with { Active = active, UpdatedAt = DateTime.UtcNow };
            WriteAtomic(MetaPath(id), JsonSerializer.SerializeToUtf8Bytes(template, Json));
            _templates[id] = template;
            return template;
        }
    }

    public bool Delete(string id)
    {
        lock (_writeLock)
        {
            if (Get(id) is null) return false;
            _templates.TryRemove(id, out _);
            foreach (var path in new[] { MetaPath(id), FramePath(id), SourcePath(id) })
                File.Delete(path);
            return true;
        }
    }

    /// <summary>JSON template untuk photobox/editor tamu (format sama dengan web/public/templates/*.json).</summary>
    public static object ToPublicJson(CustomTemplate t) => new
    {
        id = t.Id,
        name = t.Name,
        // ?v= supaya browser memuat ulang PNG setelah template diperbarui.
        frame = $"/templates/custom/{t.Id}.png?v={t.UpdatedAt.Ticks}",
        width = t.Width,
        height = t.Height,
        slots = t.Slots.Select(s => new { x = s.X, y = s.Y, w = s.W, h = s.H }),
    };

    private static string? Validate(string? name, List<TemplateSlot>? slots, string? mode, int width, int height)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > MaxNameLength || name.Any(char.IsControl))
            return $"Nama bingkai wajib diisi (maksimal {MaxNameLength} karakter).";
        if (mode is not ("auto" or "manual")) return "Mode tidak valid.";
        if (width <= 0 || height <= 0 || width > MaxSide || height > MaxSide) return "Ukuran gambar tidak valid.";
        if (slots is null || slots.Count is 0 or > MaxSlots) return $"Jumlah lubang foto harus 1 sampai {MaxSlots}.";
        foreach (var s in slots)
        {
            if (s.W < 8 || s.H < 8 || s.X < 0 || s.Y < 0 || s.X + s.W > width || s.Y + s.H > height)
                return "Ada lubang foto yang keluar dari gambar atau terlalu kecil.";
            if (s.Cut is not (null or "dark" or "rect")) return "Jenis lubang tidak valid.";
            if (s.Radius < 0 || s.Radius > Math.Min(s.W, s.H) / 2) return "Sudut lubang tidak valid.";
        }
        return null;
    }

    /// <summary>Lebar, tinggi, dan apakah PNG bisa transparan, dari header IHDR. Null jika bukan PNG.</summary>
    public static (int Width, int Height, bool HasAlpha)? ReadPngHeader(ReadOnlySpan<byte> png)
    {
        ReadOnlySpan<byte> signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        if (png.Length < 33 || !png[..8].SequenceEqual(signature) || !png.Slice(12, 4).SequenceEqual("IHDR"u8))
            return null;
        var width = BinaryPrimitives.ReadInt32BigEndian(png.Slice(16, 4));
        var height = BinaryPrimitives.ReadInt32BigEndian(png.Slice(20, 4));
        if (width <= 0 || height <= 0) return null;
        var colorType = png[25];
        // 4 = grayscale+alpha, 6 = RGBA. Palet/RGB dengan chunk tRNS juga bisa transparan.
        var hasAlpha = colorType is 4 or 6 || png.IndexOf("tRNS"u8) >= 0;
        return (width, height, hasAlpha);
    }

    private static void WriteAtomic(string path, byte[] bytes)
    {
        var temp = path + ".tmp";
        File.WriteAllBytes(temp, bytes);
        File.Move(temp, path, overwrite: true);
    }
}
