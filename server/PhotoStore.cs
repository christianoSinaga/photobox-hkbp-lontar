using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

static partial class PhotoIds
{
    [GeneratedRegex("^[a-f0-9]{16}$", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();

    // Panjang dicek juga karena $ di regex .NET menerima newline di akhir string.
    public static bool IsValid([NotNullWhen(true)] string? id) => id is { Length: 16 } && Pattern().IsMatch(id);

    public static string New() => Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
}

record StoredPhoto(string Id, string File);

/// <param name="Main">Foto berbingkai yang tampil di halaman tamu (versi terbaru).</param>
/// <param name="PreviousMains">Versi foto berbingkai sebelumnya, dari yang tertua (asli kiosk) ke terbaru.</param>
/// <param name="EditAllowed">Admin mengizinkan tamu mengedit sendiri lewat link-nya.</param>
/// <param name="EditsUsed">Jumlah simpan oleh tamu sejak izin terakhir diberikan.</param>
record SessionManifest(
    string Id,
    DateTime CreatedAt,
    StoredPhoto Main,
    List<StoredPhoto> Photos,
    List<StoredPhoto>? PreviousMains = null,
    bool EditAllowed = false,
    int EditsUsed = 0);

enum GuestEditResult { Ok, NotFound, NotAllowed }

record StorageStats(
    int Sessions,
    int SessionsToday,
    int Photos,
    long PhotoBytes,
    int LoosePhotos,
    long LoosePhotoBytes,
    long? DiskTotalBytes,
    long? DiskFreeBytes,
    DateTime? LastSessionAt);

/// <summary>
/// Penyimpanan foto di disk:
/// - photos/{id}.jpg: foto yang baru di-upload dan belum masuk sesi.
/// - sessions/{yyyy-MM-dd_HH-mm-ss}_{sessionId}/: satu folder per sesi berisi bingkai.jpg,
///   foto-01.jpg, foto-02.jpg, ..., session.json, dan bingkai-edit-01.jpg, ... jika tamu mengedit sendiri.
/// URL publik tetap memakai id foto; lokasi file dicari lewat indeks di memori.
/// </summary>
sealed partial class PhotoStore
{
    private const string ManifestName = "session.json";

    /// <summary>Batas simpan hasil edit tamu per izin; setelah itu izin otomatis mati.</summary>
    public const int MaxGuestEdits = 5;

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}_\d{2}-\d{2}-\d{2}_([a-f0-9]{16})\z", RegexOptions.CultureInvariant)]
    private static partial Regex SessionFolderPattern();

    // Nama file di dalam folder sesi. Dicek saat membaca manifest supaya tidak bisa keluar folder.
    [GeneratedRegex(@"^(bingkai(-edit-\d{2})?|foto-\d{2})\.jpg\z", RegexOptions.CultureInvariant)]
    private static partial Regex SessionFilePattern();

    private readonly string _photosDir;
    private readonly string _sessionsDir;
    private readonly ILogger _logger;
    private readonly ConcurrentDictionary<string, string> _photoPaths = new();
    private readonly ConcurrentDictionary<string, string> _sessionDirs = new();
    private readonly Lock _sessionLock = new();
    // Mengubah session.json yang sudah ada (izin edit, simpan hasil edit tamu) satu per satu.
    private readonly SemaphoreSlim _manifestLock = new(1, 1);

    public PhotoStore(string storageDir, ILogger logger)
    {
        _photosDir = Path.Combine(storageDir, "photos");
        _sessionsDir = Path.Combine(storageDir, "sessions");
        _logger = logger;
        Directory.CreateDirectory(_photosDir);
        Directory.CreateDirectory(_sessionsDir);
        MigrateFlatSessions();
        BuildIndex();
    }

    public string PhotosDir => _photosDir;
    public string SessionsDir => _sessionsDir;

    public string? GetPhotoPath(string id) =>
        PhotoIds.IsValid(id) && _photoPaths.TryGetValue(id, out var path) && File.Exists(path) ? path : null;

    /// <summary>Simpan JPEG baru sebagai foto lepas (belum masuk sesi). Mengembalikan id foto.</summary>
    public async Task<string> SaveAsync(ReadOnlyMemory<byte> jpeg, CancellationToken ct)
    {
        string id;
        do id = PhotoIds.New(); while (_photoPaths.ContainsKey(id));
        var path = Path.Combine(_photosDir, id + ".jpg");
        // Tulis ke file sementara dulu agar /f/{id} tidak pernah menyajikan file setengah jadi.
        var tempPath = Path.Combine(_photosDir, id + ".tmp");
        await File.WriteAllBytesAsync(tempPath, jpeg, ct);
        File.Move(tempPath, path);
        _photoPaths[id] = path;
        return id;
    }

    public List<PhotoInfo> ListPhotos(int take) =>
        _photoPaths
            .Where(p => File.Exists(p.Value))
            .Select(p => new PhotoInfo(p.Key, File.GetCreationTimeUtc(p.Value)))
            .OrderByDescending(p => p.CreatedAt)
            .Take(take)
            .ToList();

    /// <summary>
    /// Buat sesi dan pindahkan foto-fotonya (yang masih lepas) ke folder sesi.
    /// Mengembalikan id sesi, atau pesan error jika foto tidak valid.
    /// </summary>
    public (string? Id, string? Error) CreateSession(string mainId, IReadOnlyList<string> photoIds)
    {
        var all = photoIds.Prepend(mainId).ToList();
        if (all.Distinct().Count() != all.Count) return (null, "Foto yang sama dipakai lebih dari sekali.");

        lock (_sessionLock)
        {
            // Hanya foto lepas yang boleh dimasukkan ke sesi baru (bukan foto milik sesi lain).
            foreach (var id in all)
            {
                var path = GetPhotoPath(id);
                if (path is null || !string.Equals(Path.GetDirectoryName(path), _photosDir, StringComparison.OrdinalIgnoreCase))
                    return (null, "Foto tidak ditemukan.");
            }

            string sessionId;
            do sessionId = PhotoIds.New(); while (_sessionDirs.ContainsKey(sessionId));
            var createdAt = DateTime.UtcNow;
            var folder = Path.Combine(_sessionsDir, FolderName(createdAt, sessionId));
            Directory.CreateDirectory(folder);

            var main = new StoredPhoto(mainId, "bingkai.jpg");
            var photos = photoIds.Select((id, i) => new StoredPhoto(id, $"foto-{i + 1:00}.jpg")).ToList();
            var moved = new List<(string From, string To)>();
            try
            {
                foreach (var photo in photos.Prepend(main))
                {
                    var from = _photoPaths[photo.Id];
                    var to = Path.Combine(folder, photo.File);
                    File.Move(from, to);
                    moved.Add((from, to));
                }
                WriteManifest(folder, new SessionManifest(sessionId, createdAt, main, photos));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Kembalikan foto ke tempat semula supaya tidak ada yang hilang.
                foreach (var (from, to) in moved) File.Move(to, from);
                TryDeleteDirectory(folder);
                throw;
            }

            foreach (var (from, to) in moved) _photoPaths[Path.GetFileNameWithoutExtension(from)] = to;
            _sessionDirs[sessionId] = folder;
            return (sessionId, null);
        }
    }

    public SessionManifest? GetSession(string sessionId) =>
        PhotoIds.IsValid(sessionId) && _sessionDirs.TryGetValue(sessionId, out var folder) ? ReadManifest(folder, sessionId) : null;

    /// <summary>Nyalakan/matikan izin edit tamu. Menyalakan lagi memberi jatah simpan baru.</summary>
    public async Task<SessionManifest?> SetEditAllowedAsync(string sessionId, bool allowed)
    {
        await _manifestLock.WaitAsync();
        try
        {
            if (!PhotoIds.IsValid(sessionId) || !_sessionDirs.TryGetValue(sessionId, out var folder)) return null;
            var m = ReadManifest(folder, sessionId);
            if (m is null) return null;
            var updated = m with
            {
                EditAllowed = allowed,
                EditsUsed = allowed && !m.EditAllowed ? 0 : m.EditsUsed,
            };
            WriteManifest(folder, updated);
            return updated;
        }
        finally
        {
            _manifestLock.Release();
        }
    }

    /// <summary>
    /// Simpan hasil edit tamu sebagai foto berbingkai terbaru. Versi lama tetap disimpan (PreviousMains).
    /// Hanya jika izin aktif; setelah <see cref="MaxGuestEdits"/> kali, izin otomatis mati.
    /// </summary>
    public async Task<(GuestEditResult Result, SessionManifest? Session)> SaveGuestEditAsync(
        string sessionId, ReadOnlyMemory<byte> jpeg, CancellationToken ct)
    {
        await _manifestLock.WaitAsync(ct);
        try
        {
            if (!PhotoIds.IsValid(sessionId) || !_sessionDirs.TryGetValue(sessionId, out var folder))
                return (GuestEditResult.NotFound, null);
            var m = ReadManifest(folder, sessionId);
            if (m is null) return (GuestEditResult.NotFound, null);
            if (!m.EditAllowed || m.EditsUsed >= MaxGuestEdits) return (GuestEditResult.NotAllowed, m);

            // Nomor file berikutnya yang belum dipakai (bingkai-edit-01.jpg, -02, ...; maksimal 99).
            var number = Enumerable.Range(1, 99).FirstOrDefault(n => !File.Exists(Path.Combine(folder, $"bingkai-edit-{n:00}.jpg")));
            if (number == 0) return (GuestEditResult.NotAllowed, m);
            var file = $"bingkai-edit-{number:00}.jpg";

            string id;
            do id = PhotoIds.New(); while (_photoPaths.ContainsKey(id));
            var path = Path.Combine(folder, file);
            var tempPath = path + ".tmp";
            await File.WriteAllBytesAsync(tempPath, jpeg, ct);
            File.Move(tempPath, path);

            var editsUsed = m.EditsUsed + 1;
            var updated = m with
            {
                Main = new StoredPhoto(id, file),
                PreviousMains = [.. m.PreviousMains ?? [], m.Main],
                EditsUsed = editsUsed,
                EditAllowed = editsUsed < MaxGuestEdits,
            };
            WriteManifest(folder, updated);
            _photoPaths[id] = path;
            return (GuestEditResult.Ok, updated);
        }
        finally
        {
            _manifestLock.Release();
        }
    }

    public List<SessionManifest> ListSessions(int take) =>
        _sessionDirs
            .Select(s => ReadManifest(s.Value, s.Key))
            .OfType<SessionManifest>()
            .OrderByDescending(s => s.CreatedAt)
            .Take(take)
            .ToList();

    /// <summary>Hapus permanen satu sesi beserta semua fotonya (halaman monitor admin).</summary>
    public async Task<bool> DeleteSessionAsync(string sessionId)
    {
        await _manifestLock.WaitAsync();
        try
        {
            if (!PhotoIds.IsValid(sessionId) || !_sessionDirs.TryGetValue(sessionId, out var folder)) return false;
            var manifest = ReadManifest(folder, sessionId);
            Directory.Delete(folder, recursive: true);
            _sessionDirs.TryRemove(sessionId, out _);
            if (manifest is not null)
                foreach (var photo in AllFiles(manifest)) _photoPaths.TryRemove(photo.Id, out _);
            _statsCache = null;
            _logger.LogInformation("Sesi {Id} dihapus dari halaman monitor.", sessionId);
            return true;
        }
        finally
        {
            _manifestLock.Release();
        }
    }

    public enum DeletePhotoResult { Deleted, NotFound, IsMainPhoto }

    /// <summary>
    /// Hapus permanen satu foto: foto lepas, foto asli sesi, atau versi berbingkai lama.
    /// Foto berbingkai utama tidak bisa dihapus sendiri (halaman tamu akan rusak); hapus sesinya.
    /// </summary>
    public async Task<DeletePhotoResult> DeletePhotoAsync(string photoId)
    {
        await _manifestLock.WaitAsync();
        try
        {
            var path = GetPhotoPath(photoId);
            if (path is null) return DeletePhotoResult.NotFound;
            var folder = Path.GetDirectoryName(path)!;

            if (!string.Equals(folder, _photosDir, StringComparison.OrdinalIgnoreCase))
            {
                var match = SessionFolderPattern().Match(Path.GetFileName(folder));
                var sessionId = match.Success ? match.Groups[1].Value : "";
                var manifest = match.Success ? ReadManifest(folder, sessionId) : null;
                if (manifest is null) return DeletePhotoResult.NotFound;
                if (manifest.Main.Id == photoId) return DeletePhotoResult.IsMainPhoto;
                WriteManifest(folder, manifest with
                {
                    Photos = manifest.Photos.Where(p => p.Id != photoId).ToList(),
                    PreviousMains = (manifest.PreviousMains ?? []).Where(p => p.Id != photoId).ToList(),
                });
            }

            File.Delete(path);
            _photoPaths.TryRemove(photoId, out _);
            _statsCache = null;
            return DeletePhotoResult.Deleted;
        }
        finally
        {
            _manifestLock.Release();
        }
    }

    /// <summary>
    /// Hapus foto lepas (ter-upload tapi sesinya tidak jadi). Hanya yang lebih tua dari <paramref name="minAge"/>,
    /// supaya foto dari sesi yang sedang diunggah tidak ikut terhapus. Mengembalikan jumlah foto yang dihapus.
    /// </summary>
    public int DeleteLoosePhotos(TimeSpan minAge)
    {
        lock (_sessionLock)
        {
            var cutoff = DateTime.UtcNow - minAge;
            var deleted = 0;
            foreach (var file in new DirectoryInfo(_photosDir).EnumerateFiles("*.jpg"))
            {
                var id = Path.GetFileNameWithoutExtension(file.Name);
                if (!PhotoIds.IsValid(id) || file.LastWriteTimeUtc > cutoff) continue;
                file.Delete();
                _photoPaths.TryRemove(id, out _);
                deleted++;
            }
            _statsCache = null;
            return deleted;
        }
    }

    /// <summary>Folder sesi di disk (untuk ZIP di halaman monitor), atau null jika tidak ada.</summary>
    public string? GetSessionFolder(string sessionId) =>
        PhotoIds.IsValid(sessionId) && _sessionDirs.TryGetValue(sessionId, out var folder) && Directory.Exists(folder)
            ? folder
            : null;

    private StorageStats? _statsCache;
    private DateTime _statsCachedAt;

    /// <summary>
    /// Ringkasan untuk halaman monitor: jumlah sesi/foto, ukuran foto, dan sisa disk.
    /// Hasil disimpan 5 detik supaya banyak tab monitor yang terbuka tidak membebani disk.
    /// </summary>
    public StorageStats GetStats()
    {
        if (_statsCache is not null && DateTime.UtcNow - _statsCachedAt < TimeSpan.FromSeconds(5)) return _statsCache;

        var photos = 0;
        long photoBytes = 0;
        foreach (var file in new DirectoryInfo(_sessionsDir).EnumerateFiles("*.jpg", SearchOption.AllDirectories))
        {
            photos++;
            photoBytes += file.Length;
        }
        var loosePhotos = 0;
        long looseBytes = 0;
        foreach (var file in new DirectoryInfo(_photosDir).EnumerateFiles("*.jpg"))
        {
            loosePhotos++;
            looseBytes += file.Length;
        }

        // Nama folder sesi diawali tanggal lokal (yyyy-MM-dd), jadi "hari ini" cukup dicek dari namanya.
        var today = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var sessionsToday = _sessionDirs.Values.Count(f => Path.GetFileName(f).StartsWith(today, StringComparison.Ordinal));
        var last = ListSessions(1).FirstOrDefault()?.CreatedAt;
        var (diskTotal, diskFree) = DiskSpace(_sessionsDir);

        _statsCache = new StorageStats(
            _sessionDirs.Count, sessionsToday, photos, photoBytes, loosePhotos, looseBytes, diskTotal, diskFree, last);
        _statsCachedAt = DateTime.UtcNow;
        return _statsCache;
    }

    /// <summary>Ukuran dan sisa ruang disk tempat folder foto berada (di Docker: volume /data).</summary>
    private static (long? Total, long? Free) DiskSpace(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            var drive = DriveInfo.GetDrives()
                .Where(d => d.IsReady && full.StartsWith(d.RootDirectory.FullName, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(d => d.RootDirectory.FullName.Length)
                .FirstOrDefault();
            return drive is null ? (null, null) : (drive.TotalSize, drive.AvailableFreeSpace);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return (null, null);
        }
    }

    // ---------- Internal ----------

    /// <summary>Semua foto milik sesi: berbingkai terbaru, versi berbingkai sebelumnya, dan foto asli.</summary>
    private static IEnumerable<StoredPhoto> AllFiles(SessionManifest m) =>
        m.Photos.Prepend(m.Main).Concat(m.PreviousMains ?? []);

    /// <summary>Tulis session.json lewat file sementara supaya tidak pernah setengah tertulis.</summary>
    private static void WriteManifest(string folder, SessionManifest manifest)
    {
        var path = Path.Combine(folder, ManifestName);
        var tempPath = path + ".tmp";
        File.WriteAllText(tempPath, JsonSerializer.Serialize(manifest, JsonSerializerOptions.Web));
        File.Move(tempPath, path, overwrite: true);
    }

    private static string FolderName(DateTime createdAtUtc, string sessionId) =>
        $"{createdAtUtc.ToLocalTime().ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture)}_{sessionId}";

    /// <summary>Baca session.json dan validasi ulang semua id dan nama file di dalamnya.</summary>
    private SessionManifest? ReadManifest(string folder, string expectedId)
    {
        try
        {
            var path = Path.Combine(folder, ManifestName);
            if (!File.Exists(path)) return null;
            var m = JsonSerializer.Deserialize<SessionManifest>(File.ReadAllText(path), JsonSerializerOptions.Web);
            if (m is null || m.Id != expectedId || m.Main is null || m.Photos is null) return null;
            if (!AllFiles(m).All(p => p is not null && PhotoIds.IsValid(p.Id) && p.File is not null && SessionFilePattern().IsMatch(p.File)))
                return null;
            return m;
        }
        catch (Exception e) when (e is IOException or JsonException)
        {
            return null;
        }
    }

    private void BuildIndex()
    {
        foreach (var file in Directory.EnumerateFiles(_photosDir, "*.jpg"))
        {
            var id = Path.GetFileNameWithoutExtension(file);
            if (Path.GetExtension(file) == ".jpg" && PhotoIds.IsValid(id)) _photoPaths[id] = file;
        }

        foreach (var folder in Directory.EnumerateDirectories(_sessionsDir))
        {
            var match = SessionFolderPattern().Match(Path.GetFileName(folder));
            if (!match.Success) continue;
            var sessionId = match.Groups[1].Value;
            var manifest = ReadManifest(folder, sessionId);
            if (manifest is null)
            {
                _logger.LogWarning("Folder sesi {Folder} dilewati: session.json tidak ada atau tidak valid.", folder);
                continue;
            }
            _sessionDirs[sessionId] = folder;
            foreach (var photo in AllFiles(manifest))
                _photoPaths[photo.Id] = Path.Combine(folder, photo.File);
        }

        _logger.LogInformation("Indeks foto: {Photos} foto, {Sessions} sesi.", _photoPaths.Count, _sessionDirs.Count);
    }

    private sealed record FlatSession(string Main, List<string> Photos, DateTime CreatedAt);

    /// <summary>
    /// Sesi format lama (sessions/{id}.json, foto di photos/) dipindahkan ke format folder.
    /// Aman dijalankan berulang: file lama baru dihapus setelah folder baru lengkap.
    /// </summary>
    private void MigrateFlatSessions()
    {
        foreach (var file in Directory.EnumerateFiles(_sessionsDir, "*.json"))
        {
            var sessionId = Path.GetFileNameWithoutExtension(file);
            if (!PhotoIds.IsValid(sessionId)) continue;
            try
            {
                var old = JsonSerializer.Deserialize<FlatSession>(File.ReadAllText(file), JsonSerializerOptions.Web);
                if (old is null || !PhotoIds.IsValid(old.Main) || old.Photos is null || !old.Photos.All(PhotoIds.IsValid)) continue;

                var folder = Path.Combine(_sessionsDir, FolderName(old.CreatedAt, sessionId));
                Directory.CreateDirectory(folder);
                var main = new StoredPhoto(old.Main, "bingkai.jpg");
                var photos = old.Photos.Select((id, i) => new StoredPhoto(id, $"foto-{i + 1:00}.jpg")).ToList();
                foreach (var photo in photos.Prepend(main))
                {
                    var from = Path.Combine(_photosDir, photo.Id + ".jpg");
                    var to = Path.Combine(folder, photo.File);
                    if (File.Exists(from) && !File.Exists(to)) File.Move(from, to);
                }
                WriteManifest(folder, new SessionManifest(sessionId, old.CreatedAt, main, photos));
                File.Delete(file);
                _logger.LogInformation("Sesi {Id} dipindahkan ke folder {Folder}.", sessionId, folder);
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
            {
                _logger.LogWarning(e, "Sesi lama {File} gagal dipindahkan; dicoba lagi saat server berikutnya menyala.", file);
            }
        }
    }

    private static void TryDeleteDirectory(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
