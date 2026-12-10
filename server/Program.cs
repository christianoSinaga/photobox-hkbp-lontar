using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core.Features;

const int AdminPort = 4000;
const int PublicPort = 3000;
const long MaxPhotoBytes = 20 * 1024 * 1024;
const int MaxPhotosPerSession = 30;

var builder = WebApplication.CreateBuilder(args);
// ListenAnyIP=true hanya untuk Docker: di dalam container server harus menerima koneksi dari luar container.
// Port admin yang dibuka ke internet wajib dikunci dengan AdminSecret (lihat AdminAuth.cs dan DEPLOY.md).
var listenAnyIp = builder.Configuration.GetValue<bool>("ListenAnyIP");
builder.WebHost.ConfigureKestrel(kestrel =>
{
    if (listenAnyIp)
    {
        kestrel.ListenAnyIP(AdminPort);
        kestrel.ListenAnyIP(PublicPort);
        return;
    }
    // Laptop: hanya loopback. Port 3000 dibuka ke internet lewat VS Code Ports, bukan lewat bind ke LAN.
    kestrel.ListenLocalhost(AdminPort);
    kestrel.ListenLocalhost(PublicPort);
});

var app = builder.Build();

// Folder induk untuk photos/, sessions/ dan data/. Default: folder proyek server (saat `dotnet run`).
// Skrip start memberi --StorageDir agar versi publish tetap menyimpan ke folder server/.
var storageDir = builder.Configuration["StorageDir"] is { Length: > 0 } dir
    ? Path.GetFullPath(dir)
    : app.Environment.ContentRootPath;
var store = new PhotoStore(storageDir, app.Logger);
var templates = new TemplateStore(storageDir, app.Logger);
var searchLimiter = new SearchLimiter();
var config = new ConfigStore(Path.Combine(storageDir, "data", "config.json"));
app.Logger.LogInformation("Foto disimpan di {SessionsDir} (satu folder per sesi)", store.SessionsDir);

// Kunci admin (env AdminSecret). Wajib jika port 4000 dibuka ke internet, mis. untuk tablet.
var adminAuth = new AdminAuth(builder.Configuration["AdminSecret"]);
if (adminAuth.Enabled)
    app.Logger.LogInformation("Port admin {Port} dikunci: perangkat harus memasukkan AdminSecret.", AdminPort);
else if (listenAnyIp)
    app.Logger.LogWarning("AdminSecret kosong: port admin {Port} TANPA kunci. Hanya aman jika di-publish ke 127.0.0.1.", AdminPort);

// \z, bukan $, supaya path yang diakhiri newline tidak lolos.
// GET: halaman/foto tamu, editor tamu (/e/{sesi}, /e/{sesi}/session) dan aset editor tamu (/g/...).
var publicGetRegex = new Regex(
    @"^/(?:cari|[pfds]/[a-f0-9]{16}|e/[a-f0-9]{16}(?:/session)?|g/[A-Za-z0-9][A-Za-z0-9._/-]*)\z",
    RegexOptions.CultureInvariant);
// POST: hanya simpan hasil edit tamu (server tetap menolak jika izin edit sesi itu tidak aktif).
var publicPostRegex = new Regex(@"^/e/[a-f0-9]{16}/bingkai\z", RegexOptions.CultureInvariant);

// Batas keamanan: port publik hanya boleh route tamu di atas. Selain itu 404, termasuk aplikasi Vue admin.
// Penjagaan berdasarkan port lokal koneksi, tidak pernah berdasarkan header Host.
app.Use(async (ctx, next) =>
{
    var port = ctx.Connection.LocalPort;
    if (port == PublicPort)
    {
        var path = ctx.Request.Path.Value ?? "";
        // Halaman utama domain tamu = pencarian foto (bukan aplikasi kiosk dari wwwroot/index.html).
        if (path == "/")
        {
            path = "/cari";
            ctx.Request.Path = path;
        }
        var allowed = !path.Contains("..", StringComparison.Ordinal) && (
            HttpMethods.IsGet(ctx.Request.Method) ? publicGetRegex.IsMatch(path)
            : HttpMethods.IsPost(ctx.Request.Method) && publicPostRegex.IsMatch(path));
        if (!allowed)
        {
            ctx.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        ctx.Response.Headers["X-Robots-Tag"] = "noindex, nofollow";
        ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
        ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
    }
    else if (port != AdminPort)
    {
        ctx.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }
    await next();
});

// Port admin: jika AdminSecret diisi, semua request (aplikasi Vue, /api, foto) butuh login dulu.
app.Use(async (ctx, next) =>
{
    if (ctx.Connection.LocalPort != AdminPort || adminAuth.IsAuthenticated(ctx)
        || ctx.Request.Path.Equals("/login", StringComparison.OrdinalIgnoreCase))
    {
        await next();
        return;
    }
    if (ctx.Request.Path.StartsWithSegments("/api"))
        ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
    else if (HttpMethods.IsGet(ctx.Request.Method) || HttpMethods.IsHead(ctx.Request.Method))
        ctx.Response.Redirect("/login");
    else
        ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
});

// Routing dipasang SETELAH penjaga port, supaya "/" yang diubah menjadi "/cari" di port publik ikut dipakai
// saat memilih endpoint. (Tanpa baris ini, ASP.NET memilih endpoint sebelum middleware di atas berjalan.)
app.UseRouting();
app.UseDefaultFiles();
app.UseStaticFiles();

// ---------- Login admin (port 4000; port 3000 sudah diblokir middleware) ----------

app.MapGet("/login", (HttpContext ctx) =>
    !adminAuth.Enabled || adminAuth.IsAuthenticated(ctx)
        ? Results.Redirect("/")
        : Results.Content(AdminAuth.LoginPage(null), "text/html; charset=utf-8"));

app.MapPost("/login", async (HttpContext ctx) =>
{
    if (!adminAuth.Enabled) return Results.Redirect("/");
    var form = ctx.Request.HasFormContentType ? await ctx.Request.ReadFormAsync(ctx.RequestAborted) : null;
    return await adminAuth.TryLoginAsync(ctx, form?["secret"]) switch
    {
        AdminAuth.LoginResult.Ok => Results.Redirect("/"),
        AdminAuth.LoginResult.Locked => Results.Content(
            AdminAuth.LoginPage("Terlalu banyak percobaan salah. Coba lagi dalam beberapa menit."),
            "text/html; charset=utf-8", statusCode: StatusCodes.Status429TooManyRequests),
        _ => Results.Content(AdminAuth.LoginPage("Kunci salah."), "text/html; charset=utf-8",
            statusCode: StatusCodes.Status401Unauthorized),
    };
});

app.MapPost("/logout", (HttpContext ctx) =>
{
    AdminAuth.Logout(ctx);
    return Results.Redirect(adminAuth.Enabled ? "/login" : "/");
});

// ---------- Admin (port 4000) ----------

var api = app.MapGroup("/api");

api.MapGet("/config", () => new ConfigDto(config.PublicBaseUrl));

api.MapPut("/config", (ConfigDto body) =>
{
    if (!TryNormalizeBaseUrl(body.PublicBaseUrl, out var normalized))
        return Results.BadRequest(new { error = "URL publik harus berupa alamat http(s) lengkap." });
    config.Set(normalized);
    return Results.Ok(new ConfigDto(normalized));
});

api.MapPost("/photos", async (HttpContext ctx) =>
{
    var (jpeg, error) = await ReadJpegBodyAsync(ctx);
    if (error is not null) return error;

    var id = await store.SaveAsync(jpeg, ctx.RequestAborted);
    var baseUrl = config.PublicBaseUrl;
    return Results.Ok(new PhotoCreated(id, baseUrl is null ? null : $"{baseUrl}/p/{id}"));
});

api.MapGet("/photos", (int? limit) => store.ListPhotos(Math.Clamp(limit ?? 60, 1, 500)));

// Sesi = satu foto template (main) + semua foto mentah dari sesi itu, di balik satu QR.
// Foto-fotonya dipindahkan ke folder sesi sendiri.
api.MapPost("/sessions", (SessionRequest body) =>
{
    var photoIds = body.Photos ?? [];
    if (!PhotoIds.IsValid(body.Main) || photoIds.Count > MaxPhotosPerSession || !photoIds.All(PhotoIds.IsValid))
        return Results.BadRequest(new { error = "ID foto tidak valid." });

    var (id, code, error) = store.CreateSession(body.Main, photoIds);
    if (id is null || code is null) return Results.BadRequest(new { error });

    var baseUrl = config.PublicBaseUrl;
    return Results.Ok(new SessionCreated(id, baseUrl is null ? null : $"{baseUrl}/s/{id}", code));
});

// q (opsional): saring sesi yang kodenya diawali angka itu.
api.MapGet("/sessions", (int? limit, string? q) =>
    store.ListSessions(Math.Clamp(limit ?? 60, 1, 500), q)
        .Select(s => new SessionInfo(s.Id, s.Main.Id, s.Photos.Count, s.CreatedAt, s.EditAllowed, s.EditsUsed, s.Code)));

// Admin mengizinkan (atau mencabut izin) tamu mengedit sendiri lewat link sesinya.
api.MapPut("/sessions/{id}/edit", async (string id, EditPermissionRequest body) =>
{
    var session = PhotoIds.IsValid(id) ? await store.SetEditAllowedAsync(id, body.Allowed) : null;
    return session is null
        ? Results.NotFound()
        : Results.Ok(new EditPermission(session.EditAllowed, session.EditsUsed, PhotoStore.MaxGuestEdits));
});

// ---------- Monitor (admin): pantau, unduh, dan hapus foto. Halaman: /monitor ----------

app.MapGet("/monitor", () =>
{
    var page = Path.Combine(app.Environment.WebRootPath ?? "", "monitor.html");
    return File.Exists(page) ? Results.File(page, "text/html; charset=utf-8") : Results.NotFound();
});

api.MapGet("/stats", () => store.GetStats());

api.MapGet("/sessions/{id}", (string id) =>
{
    var session = PhotoIds.IsValid(id) ? store.GetSession(id) : null;
    if (session is null) return Results.NotFound();
    List<string> Existing(IEnumerable<StoredPhoto> photos) =>
        photos.Select(p => p.Id).Where(p => store.GetPhotoPath(p) is not null).ToList();
    return Results.Ok(new SessionDetail(
        session.Id,
        session.CreatedAt,
        Path.GetFileName(store.GetSessionFolder(id) ?? ""),
        session.Main.Id,
        Existing(session.Photos),
        Existing(Enumerable.Reverse(session.PreviousMains ?? [])),
        session.EditAllowed,
        session.EditsUsed,
        session.Code));
});

// ZIP satu sesi, atau beberapa sesi sekaligus: /api/sessions/zip?ids=a,b,c (satu folder per sesi di dalam ZIP).
api.MapGet("/sessions/{id}/zip", async (string id, HttpContext ctx) =>
{
    var folder = PhotoIds.IsValid(id) ? store.GetSessionFolder(id) : null;
    if (folder is null) return Results.NotFound();
    await WriteZipAsync(ctx, $"{Path.GetFileName(folder)}.zip", [folder]);
    return Results.Empty;
});

api.MapGet("/sessions/zip", async (string? ids, HttpContext ctx) =>
{
    var list = (ids ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Distinct().ToList();
    if (list.Count == 0 || list.Count > 500 || !list.All(PhotoIds.IsValid))
        return Results.BadRequest(new { error = "Daftar sesi tidak valid." });
    var folders = list.Select(store.GetSessionFolder).OfType<string>().ToList();
    if (folders.Count == 0) return Results.NotFound();
    await WriteZipAsync(ctx, $"photobox-{DateTime.Now:yyyy-MM-dd_HH-mm}_{folders.Count}-sesi.zip", folders);
    return Results.Empty;
});

api.MapDelete("/sessions/{id}", async (string id) =>
    await store.DeleteSessionAsync(id) ? Results.NoContent() : Results.NotFound());

api.MapDelete("/photos/loose", () =>
    Results.Ok(new { deleted = store.DeleteLoosePhotos(TimeSpan.FromMinutes(15)) }));

api.MapDelete("/photos/{id}", async (string id) => await store.DeletePhotoAsync(id) switch
{
    PhotoStore.DeletePhotoResult.Deleted => Results.NoContent(),
    PhotoStore.DeletePhotoResult.IsMainPhoto => Results.Conflict(
        new { error = "Foto berbingkai utama tidak bisa dihapus sendiri. Hapus sesinya." }),
    _ => Results.NotFound(),
});

// ---------- Designer (admin): bingkai buatan sendiri dari PNG (mis. Canva). Halaman: /designer ----------

app.MapGet("/designer", () =>
{
    var page = Path.Combine(app.Environment.WebRootPath ?? "", "designer.html");
    return File.Exists(page) ? Results.File(page, "text/html; charset=utf-8") : Results.NotFound();
});

api.MapGet("/templates", () => templates.List());

api.MapGet("/templates/{id}/frame", (string id, HttpContext ctx) =>
    TemplatePng(ctx, templates.Get(id) is null ? null : templates.FramePath(id)));

api.MapGet("/templates/{id}/source", (string id, HttpContext ctx) =>
    TemplatePng(ctx, templates.Get(id) is null ? null : templates.SourcePath(id)));

// Tipe kembalian ditulis eksplisit supaya tidak dianggap RequestDelegate (yang membuang hasilnya).
api.MapPost("/templates", Task<IResult> (HttpContext ctx) => SaveTemplateAsync(ctx, null));

api.MapPut("/templates/{id}", async (string id, HttpContext ctx) =>
    PhotoIds.IsValid(id) ? await SaveTemplateAsync(ctx, id) : Results.NotFound());

api.MapPut("/templates/{id}/active", (string id, TemplateActiveRequest body) =>
    templates.SetActive(id, body.Active) is { } t ? Results.Ok(t) : Results.NotFound());

api.MapDelete("/templates/{id}", (string id) => templates.Delete(id) ? Results.NoContent() : Results.NotFound());

// Template aktif untuk photobox (port admin) dan editor tamu (/g/..., port publik).
// Melengkapi web/public/templates/index.json yang dibuild bersama aplikasi.
var customTemplateFile = new Regex(@"^([a-f0-9]{16})\.(json|png)\z", RegexOptions.CultureInvariant);
foreach (var prefix in new[] { "", "/g" })
{
    app.MapGet($"{prefix}/templates/custom/index.json", (HttpContext ctx) =>
    {
        ctx.Response.Headers.CacheControl = "no-cache";
        return templates.List().Where(t => t.Active).Select(t => $"/templates/custom/{t.Id}.json");
    });

    app.MapGet(prefix + "/templates/custom/{file}", (string file, HttpContext ctx) =>
    {
        var match = customTemplateFile.Match(file);
        var t = match.Success ? templates.Get(match.Groups[1].Value) : null;
        if (t is null || !t.Active) return Results.NotFound();
        if (match.Groups[2].Value == "png") return TemplatePng(ctx, templates.FramePath(t.Id));
        ctx.Response.Headers.CacheControl = "no-cache";
        return Results.Json(TemplateStore.ToPublicJson(t));
    });
}

// ---------- Publik (port 3000, juga bisa diakses dari port 4000) ----------

app.MapGet("/s/{id}", (string id) =>
{
    var session = PhotoIds.IsValid(id) ? store.GetSession(id) : null;
    if (session is null || store.GetPhotoPath(session.Main.Id) is null) return Results.NotFound();
    List<string> Existing(IEnumerable<StoredPhoto> photos) =>
        photos.Select(p => p.Id).Where(p => store.GetPhotoPath(p) is not null).ToList();
    return Results.Content(
        PublicPage.RenderSession(
            session.Id,
            session.Main.Id,
            Existing(session.Photos),
            Existing(Enumerable.Reverse(session.PreviousMains ?? [])),
            GuestEditsLeft(session),
            session.Code),
        "text/html; charset=utf-8");
});

// Halaman utama domain tamu ("/" di port publik): cari foto dengan kode 6 angka dari layar photobox.
// Kode cocok = langsung ke halaman sesi. Percobaan gagal dibatasi (SearchLimiter) supaya kode tidak bisa ditebak massal.
app.MapGet("/cari", (string? k, HttpContext ctx) =>
{
    IResult Page(string? typed, PublicPage.SearchState state, int status = StatusCodes.Status200OK) =>
        Results.Content(PublicPage.RenderSearch(typed, state), "text/html; charset=utf-8", statusCode: status);

    var typed = k?.Trim();
    if (string.IsNullOrEmpty(typed)) return Page(null, PublicPage.SearchState.Empty);
    if (searchLimiter.IsBlocked(ctx))
        return Page(typed, PublicPage.SearchState.Blocked, StatusCodes.Status429TooManyRequests);

    var code = SessionCode.Normalize(typed);
    var session = code is null ? null : store.FindByCode(code);
    if (session is null || store.GetPhotoPath(session.Main.Id) is null)
    {
        searchLimiter.RecordFailure(ctx);
        return Page(typed, code is null ? PublicPage.SearchState.Invalid : PublicPage.SearchState.NotFound);
    }
    return Results.Redirect($"/s/{session.Id}");
});

// ---------- Edit oleh tamu (hanya jika admin memberi izin untuk sesi itu) ----------

// Halaman editor tamu (hasil build web/guest.html di wwwroot/g). Tanpa izin: kembali ke halaman sesi.
app.MapGet("/e/{id}", (string id) =>
{
    var session = PhotoIds.IsValid(id) ? store.GetSession(id) : null;
    if (session is null) return Results.NotFound();
    if (GuestEditsLeft(session) == 0) return Results.Redirect($"/s/{id}");
    var page = Path.Combine(app.Environment.WebRootPath ?? "", "g", "guest.html");
    return File.Exists(page) ? Results.File(page, "text/html; charset=utf-8") : Results.NotFound();
});

app.MapGet("/e/{id}/session", (string id, HttpContext ctx) =>
{
    var session = PhotoIds.IsValid(id) ? store.GetSession(id) : null;
    if (session is null) return Results.NotFound();
    ctx.Response.Headers.CacheControl = "no-store";
    var photos = session.Photos.Select(p => p.Id).Where(p => store.GetPhotoPath(p) is not null).ToList();
    return Results.Ok(new GuestSession(GuestEditsLeft(session) > 0, GuestEditsLeft(session), session.Main.Id, photos));
});

app.MapPost("/e/{id}/bingkai", async (string id, HttpContext ctx) =>
{
    if (!PhotoIds.IsValid(id)) return Results.NotFound();
    var (jpeg, error) = await ReadJpegBodyAsync(ctx);
    if (error is not null) return error;

    var (result, session) = await store.SaveGuestEditAsync(id, jpeg, ctx.RequestAborted);
    return result switch
    {
        GuestEditResult.Ok => Results.Ok(new GuestEditSaved(session!.Main.Id, GuestEditsLeft(session))),
        GuestEditResult.NotAllowed => Results.Json(
            new { error = "Izin edit untuk foto ini sudah tidak aktif." }, statusCode: StatusCodes.Status403Forbidden),
        _ => Results.NotFound(),
    };
});

app.MapGet("/p/{id}", (string id) =>
{
    if (!PhotoIds.IsValid(id) || store.GetPhotoPath(id) is null) return Results.NotFound();
    return Results.Content(PublicPage.Render(id), "text/html; charset=utf-8");
});

app.MapGet("/f/{id}", (string id) =>
{
    var path = PhotoIds.IsValid(id) ? store.GetPhotoPath(id) : null;
    return path is null ? Results.NotFound() : Results.File(path, "image/jpeg");
});

app.MapGet("/d/{id}", (string id) =>
{
    var path = PhotoIds.IsValid(id) ? store.GetPhotoPath(id) : null;
    return path is null ? Results.NotFound() : Results.File(path, "image/jpeg", $"natal-naposo-{id}.jpg");
});

app.Run();

/// <summary>
/// Kirim ZIP sambil dibuat (streaming), tanpa menampung seluruh isinya di RAM atau disk.
/// JPEG disimpan tanpa kompresi ulang (sudah terkompresi), jadi cepat.
/// </summary>
static async Task WriteZipAsync(HttpContext ctx, string fileName, IReadOnlyList<string> folders)
{
    ctx.Response.ContentType = "application/zip";
    ctx.Response.Headers.ContentDisposition = $"attachment; filename=\"{fileName}\"";
    // ZipArchive menulis direktori ZIP secara sinkron; diizinkan khusus untuk respons ini.
    var bodyControl = ctx.Features.Get<IHttpBodyControlFeature>();
    if (bodyControl is not null) bodyControl.AllowSynchronousIO = true;

    using var zip = new ZipArchive(ctx.Response.Body, ZipArchiveMode.Create, leaveOpen: true);
    foreach (var folder in folders)
    {
        var prefix = folders.Count > 1 ? Path.GetFileName(folder) + "/" : "";
        foreach (var file in Directory.EnumerateFiles(folder, "*.jpg").Order(StringComparer.Ordinal))
        {
            var entry = zip.CreateEntry(prefix + Path.GetFileName(file), CompressionLevel.NoCompression);
            await using var source = File.OpenRead(file);
            await using var target = entry.Open();
            await source.CopyToAsync(target, ctx.RequestAborted);
        }
    }
}

static int GuestEditsLeft(SessionManifest s) =>
    s.EditAllowed ? Math.Max(0, PhotoStore.MaxGuestEdits - s.EditsUsed) : 0;

/// <summary>
/// Baca body JPEG (upload admin dan hasil edit tamu): cek Content-Type, ukuran maksimal, dan tanda tangan JPEG.
/// Mengembalikan isi file, atau hasil error yang langsung dikirim ke klien.
/// </summary>
async Task<(ReadOnlyMemory<byte> Jpeg, IResult? Error)> ReadJpegBodyAsync(HttpContext ctx)
{
    var mediaType = ctx.Request.ContentType?.Split(';', 2)[0].Trim();
    if (!string.Equals(mediaType, "image/jpeg", StringComparison.OrdinalIgnoreCase))
        return (default, Results.StatusCode(StatusCodes.Status415UnsupportedMediaType));

    var sizeFeature = ctx.Features.Get<IHttpMaxRequestBodySizeFeature>();
    if (sizeFeature is { IsReadOnly: false }) sizeFeature.MaxRequestBodySize = MaxPhotoBytes;
    if (ctx.Request.ContentLength > MaxPhotoBytes)
        return (default, Results.StatusCode(StatusCodes.Status413PayloadTooLarge));

    // Upload lewat internet bisa tersendat sebentar saat sinyal naik-turun.
    // Default Kestrel memutus koneksi di bawah 240 B/s setelah 5 detik; untuk foto dibuat lebih sabar.
    var rateFeature = ctx.Features.Get<IHttpMinRequestBodyDataRateFeature>();
    if (rateFeature is not null)
        rateFeature.MinDataRate = new Microsoft.AspNetCore.Server.Kestrel.Core.MinDataRate(bytesPerSecond: 100, gracePeriod: TimeSpan.FromSeconds(30));

    using var buffer = new MemoryStream();
    try
    {
        await ctx.Request.Body.CopyToAsync(buffer, ctx.RequestAborted);
    }
    catch (BadHttpRequestException e)
    {
        // 413 = terlalu besar, 408 = koneksi terlalu lambat/terputus. Aplikasi menampilkan tombol Coba Lagi.
        app.Logger.LogWarning("Upload foto gagal ({Status}): {Message}", e.StatusCode, e.Message);
        return (default, Results.StatusCode(e.StatusCode));
    }

    var bytes = buffer.ToArray();
    if (bytes.Length < 4 || bytes[0] != 0xFF || bytes[1] != 0xD8 || bytes[2] != 0xFF)
        return (default, Results.BadRequest(new { error = "Body bukan file JPEG." }));
    return (bytes, null);
}

/// <summary>PNG template dengan Last-Modified, supaya browser cukup memeriksa ulang (304) tanpa unduh ulang.</summary>
static IResult TemplatePng(HttpContext ctx, string? path)
{
    if (path is null || !File.Exists(path)) return Results.NotFound();
    ctx.Response.Headers.CacheControl = "no-cache";
    var modified = File.GetLastWriteTimeUtc(path);
    return Results.File(path, "image/png", lastModified: modified,
        entityTag: new Microsoft.Net.Http.Headers.EntityTagHeaderValue($"\"{modified.Ticks:x}\""));
}

/// <summary>
/// Simpan template dari halaman designer. Form multipart: "meta" (JSON TemplateMeta), "frame" (PNG dengan lubang
/// transparan) dan "source" (PNG asli; wajib untuk template baru, opsional saat memperbarui).
/// </summary>
async Task<IResult> SaveTemplateAsync(HttpContext ctx, string? id)
{
    if (!ctx.Request.HasFormContentType) return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
    var sizeFeature = ctx.Features.Get<IHttpMaxRequestBodySizeFeature>();
    if (sizeFeature is { IsReadOnly: false }) sizeFeature.MaxRequestBodySize = 2 * TemplateStore.MaxPngBytes + 1024 * 1024;

    IFormCollection form;
    try
    {
        form = await ctx.Request.ReadFormAsync(ctx.RequestAborted);
    }
    catch (BadHttpRequestException e)
    {
        return Results.StatusCode(e.StatusCode);
    }
    catch (InvalidDataException)
    {
        return Results.BadRequest(new { error = "Form tidak valid." });
    }

    TemplateMeta? meta;
    try
    {
        meta = JsonSerializer.Deserialize<TemplateMeta>(form["meta"].ToString(), JsonSerializerOptions.Web);
    }
    catch (JsonException)
    {
        meta = null;
    }
    if (meta is null) return Results.BadRequest(new { error = "Data bingkai tidak valid." });

    var files = new Dictionary<string, byte[]?>();
    foreach (var name in new[] { "frame", "source" })
    {
        var file = form.Files[name];
        if (file is null || file.Length == 0)
        {
            files[name] = null;
            continue;
        }
        if (file.Length > TemplateStore.MaxPngBytes)
            return Results.BadRequest(new { error = $"File PNG maksimal {TemplateStore.MaxPngBytes / 1024 / 1024} MB." });
        using var buffer = new MemoryStream();
        await file.CopyToAsync(buffer, ctx.RequestAborted);
        files[name] = buffer.ToArray();
    }
    if (files["frame"] is not { } frame) return Results.BadRequest(new { error = "PNG bingkai wajib dikirim." });

    var (template, error) = templates.Save(id, meta, frame, files["source"]);
    if (template is null) return error is null ? Results.NotFound() : Results.BadRequest(new { error });
    return Results.Ok(template);
}

static bool TryNormalizeBaseUrl(string? input, out string? normalized)
{
    normalized = null;
    if (string.IsNullOrWhiteSpace(input)) return true;
    if (!Uri.TryCreate(input.Trim(), UriKind.Absolute, out var uri)) return false;
    if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) return false;
    if (uri.Query.Length > 0 || uri.Fragment.Length > 0 || uri.UserInfo.Length > 0) return false;
    normalized = uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
    return true;
}

record ConfigDto(string? PublicBaseUrl);
record PhotoCreated(string Id, string? Url);
record PhotoInfo(string Id, DateTime CreatedAt);
record SessionRequest(string? Main, List<string>? Photos);
record SessionCreated(string Id, string? Url, string Code);
record SessionInfo(
    string Id, string Main, int PhotoCount, DateTime CreatedAt, bool EditAllowed, int EditsUsed, string? Code);
record EditPermissionRequest(bool Allowed);
record EditPermission(bool EditAllowed, int EditsUsed, int MaxEdits);
record GuestSession(bool Allowed, int EditsLeft, string Main, List<string> Photos);
record GuestEditSaved(string Main, int EditsLeft);
record TemplateActiveRequest(bool Active);
record SessionDetail(
    string Id, DateTime CreatedAt, string Folder, string Main, List<string> Photos,
    List<string> PreviousMains, bool EditAllowed, int EditsUsed, string? Code);

/// <summary>URL publik disimpan di memori dan di disk, supaya tetap ada setelah server restart.</summary>
sealed class ConfigStore
{
    private readonly string _path;
    private readonly Lock _lock = new();
    private string? _publicBaseUrl;

    public ConfigStore(string path)
    {
        _path = path;
        try
        {
            if (File.Exists(path))
                _publicBaseUrl = JsonSerializer.Deserialize<ConfigDto>(File.ReadAllText(path), JsonSerializerOptions.Web)?.PublicBaseUrl;
        }
        catch (Exception e) when (e is IOException or JsonException)
        {
            _publicBaseUrl = null;
        }
    }

    public string? PublicBaseUrl
    {
        get { lock (_lock) return _publicBaseUrl; }
    }

    public void Set(string? value)
    {
        lock (_lock)
        {
            _publicBaseUrl = value;
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, JsonSerializer.Serialize(new ConfigDto(value), JsonSerializerOptions.Web));
        }
    }
}

static class PublicPage
{
    // Semua id sudah lolos validasi hex, jadi aman disisipkan langsung ke HTML.

    public static string Render(string id) => Layout($$"""
          <img class="photo" src="/f/{{id}}" alt="Foto Natal Remaja Naposo">
          <a class="btn" href="/d/{{id}}" download="natal-naposo-{{id}}.jpg">Download Foto</a>
          <p class="hint"><strong>Pengguna iPhone:</strong> tekan lama foto di atas, lalu pilih <strong>Simpan ke Foto</strong>.</p>
        """);

    /// <param name="previousMainIds">Versi foto berbingkai sebelumnya, dari yang terbaru.</param>
    /// <param name="editsLeft">Sisa jatah simpan edit tamu; 0 = tombol edit tidak ditampilkan.</param>
    public static string RenderSession(
        string sessionId, string mainId, IReadOnlyList<string> photoIds,
        IReadOnlyList<string> previousMainIds, int editsLeft, string? code)
    {
        static string Grid(IEnumerable<string> ids, string altPrefix) => string.Concat(ids.Select((id, i) => $$"""
                <figure>
                  <a href="/f/{{id}}"><img src="/f/{{id}}" alt="{{altPrefix}} {{i + 1}}" loading="lazy"></a>
                  <a class="btn small" href="/d/{{id}}" download="natal-naposo-{{id}}.jpg">Download</a>
                </figure>

            """));

        var edit = editsLeft <= 0 ? "" : $$"""
              <a class="btn outline" href="/e/{{sessionId}}">Edit Foto Sendiri</a>
              <p class="note">Kamu boleh menyimpan hasil edit {{editsLeft}} kali lagi. Foto sebelumnya tetap tersimpan.</p>
            """;
        var others = photoIds.Count == 0 ? "" : $$"""
              <h2>Semua foto ({{photoIds.Count}})</h2>
              <p class="note">Foto asli tanpa bingkai. Sentuh foto untuk melihat ukuran penuh.</p>
              <div class="grid">
            {{Grid(photoIds, "Foto")}}
              </div>
            """;
        var previous = previousMainIds.Count == 0 ? "" : $$"""
              <h2>Versi sebelumnya ({{previousMainIds.Count}})</h2>
              <p class="note">Foto berbingkai sebelum diedit, dari yang terbaru.</p>
              <div class="grid">
            {{Grid(previousMainIds, "Versi")}}
              </div>
            """;
        var codeBox = code is null ? "" : $$"""
              <div class="code-box">
                <span class="code-label">Kode fotomu</span>
                <strong class="code">{{FormatCode(code)}}</strong>
                <span class="code-note">Simpan kode ini untuk mencari fotomu lagi di <a href="/">halaman utama</a>.</span>
              </div>
            """;
        return Layout($$"""
              <img class="photo" src="/f/{{mainId}}" alt="Foto Natal Remaja Naposo">
              <a class="btn" href="/d/{{mainId}}" download="natal-naposo-{{mainId}}.jpg">Download Foto</a>
            {{codeBox}}
            {{edit}}
              <p class="hint"><strong>Pengguna iPhone:</strong> tekan lama foto, lalu pilih <strong>Simpan ke Foto</strong>.</p>
            {{others}}
            {{previous}}
            """);
    }

    /// <summary>"482915" -> "482 915", lebih mudah dibaca dan dicatat.</summary>
    public static string FormatCode(string code) => $"{code[..3]} {code[3..]}";

    public enum SearchState { Empty, Invalid, NotFound, Blocked }

    /// <param name="typed">Teks yang diketik tamu (ditampilkan ulang di kotak pencarian).</param>
    public static string RenderSearch(string? typed, SearchState state)
    {
        var value = WebUtility.HtmlEncode(typed ?? "");
        var body = state switch
        {
            SearchState.Invalid => """
              <p class="message">Kode harus 6 angka, seperti yang tampil di layar photobox.</p>
            """,
            SearchState.NotFound => """
              <p class="message">Kode tidak ditemukan.</p>
              <p class="note">Periksa lagi 6 angka yang tampil di layar photobox. Jika baru saja berfoto,
              coba lagi beberapa saat lagi.</p>
            """,
            SearchState.Blocked => """
              <p class="message">Terlalu banyak percobaan.</p>
              <p class="note">Tunggu sekitar 10 menit, lalu coba lagi. Kamu juga bisa memindai ulang kode QR
              di layar photobox.</p>
            """,
            _ => """
              <p class="note">Masukkan kode 6 angka yang tampil di layar photobox setelah kamu berfoto.</p>
            """,
        };

        return Layout($$"""
              <h2 class="search-title">Cari fotomu</h2>
              <form class="search" method="get" action="/cari" role="search">
                <label class="search-field">
                  <input name="k" value="{{value}}" placeholder="6 angka" maxlength="7"
                         inputmode="numeric" pattern="[0-9 ]*" autocomplete="off" required>
                </label>
                <button class="btn" type="submit">Cari</button>
              </form>
            {{body}}
            """);
    }

    private static string Layout(string body) => $$"""
        <!doctype html>
        <html lang="id">
        <head>
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <meta name="robots" content="noindex, nofollow">
        <meta name="theme-color" content="#0c1612">
        <title>Foto Natal Remaja Naposo · HKBP Lontar 2026</title>
        {{Brand.FaviconLink}}
        <link rel="preconnect" href="https://fonts.googleapis.com">
        <link rel="preconnect" href="https://fonts.gstatic.com" crossorigin>
        <link rel="stylesheet" href="https://fonts.googleapis.com/css2?family=Cormorant+Garamond:wght@500&family=Plus+Jakarta+Sans:wght@400;600;700&display=swap">
        <style>
          :root {
            --bg: #0c1612; --surface: #13211b; --line: rgba(244,241,234,.1);
            --text: #f4f1ea; --muted: #a3aea8; --gold: #c9a45c;
          }
          * { box-sizing: border-box; }
          body {
            margin: 0; min-height: 100vh; background: var(--bg); color: var(--text);
            font-family: "Plus Jakarta Sans", system-ui, -apple-system, "Segoe UI", Roboto, sans-serif;
            -webkit-font-smoothing: antialiased;
          }
          main { width: 100%; max-width: 560px; margin: 0 auto; padding: 32px 20px 40px; }
          header { margin-bottom: 24px; }
          .eyebrow { margin: 0; font-size: .75rem; font-weight: 700; letter-spacing: .2em; text-transform: uppercase; color: var(--gold); }
          h1 { margin: 6px 0 0; font-family: "Cormorant Garamond", Georgia, serif; font-weight: 500; font-size: 2.6rem; line-height: 1.05; }
          h2 { margin: 40px 0 4px; font-size: 1.15rem; font-weight: 700; }
          img { display: block; -webkit-touch-callout: default; }
          .photo { width: 100%; border-radius: 12px; background: #fff; box-shadow: 0 16px 40px rgba(0,0,0,.4); }
          .btn {
            display: block; width: 100%; margin-top: 16px; padding: 17px; border-radius: 14px;
            background: var(--gold); color: #1a1408; text-decoration: none; text-align: center;
            font-size: 1.05rem; font-weight: 700;
          }
          .btn:active { opacity: .85; }
          .btn.outline { background: transparent; color: var(--gold); border: 1px solid var(--gold); margin-top: 12px; }
          .btn.outline + .note { margin-top: 8px; }
          .btn.small {
            margin-top: 8px; padding: 10px; border-radius: 10px; font-size: .9rem;
            background: transparent; color: var(--text); border: 1px solid rgba(244,241,234,.22);
          }
          .hint { margin: 14px 0 0; color: var(--muted); font-size: .9rem; line-height: 1.55; }
          .hint strong { color: var(--text); font-weight: 600; }
          .note { margin: 0 0 16px; color: var(--muted); font-size: .9rem; }
          .grid { display: grid; grid-template-columns: 1fr 1fr; gap: 14px; }
          figure { margin: 0; }
          figure img { width: 100%; aspect-ratio: 16 / 9; object-fit: cover; border-radius: 10px; background: #000; }
          .code-box {
            display: flex; flex-direction: column; align-items: center; gap: 4px; margin-top: 16px; padding: 16px;
            border-radius: 14px; background: var(--surface); border: 1px solid var(--line); text-align: center;
          }
          .code-label { color: var(--muted); font-size: .8rem; font-weight: 700; letter-spacing: .14em; text-transform: uppercase; }
          .code { font-size: 2rem; letter-spacing: .12em; font-variant-numeric: tabular-nums; }
          .code-note { color: var(--muted); font-size: .85rem; }
          .code-note a { color: var(--gold); }
          .search-title { margin: 8px 0 12px; }
          .search { margin-bottom: 20px; }
          .search .btn { margin-top: 10px; border: none; cursor: pointer; font: inherit; font-weight: 700; }
          .search-field {
            display: flex; align-items: center; gap: 2px; padding: 0 16px; border-radius: 14px;
            background: var(--surface); border: 1px solid rgba(244,241,234,.22);
          }
          .search-field:focus-within { border-color: var(--gold); }
          .search-field input {
            flex: 1; min-width: 0; padding: 16px 4px; border: none; outline: none; background: transparent;
            color: var(--text); font: inherit; font-size: 1.6rem; font-weight: 700; letter-spacing: .3em; text-align: center;
          }
          .search-field input::placeholder { font-size: 1.1rem; font-weight: 400; letter-spacing: normal; }
          .message { margin: 8px 0 12px; font-size: 1.05rem; }
          footer { margin-top: 40px; padding-top: 20px; border-top: 1px solid var(--line); color: var(--muted); font-size: .85rem; text-align: center; }
        </style>
        </head>
        <body>
        <main>
          <header>
            <p class="eyebrow">HKBP Lontar · 19 Desember 2026</p>
            <h1>Natal Remaja Naposo</h1>
          </header>
        {{body}}
          <footer>Selamat Natal. Tuhan memberkati.</footer>
        </main>
        </body>
        </html>
        """;
}
