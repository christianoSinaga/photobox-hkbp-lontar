using System.Net;
using System.Security.Cryptography;
using System.Text;

/// <summary>
/// Kunci untuk port admin (4000) saat port itu dibuka ke internet (mis. untuk tablet).
/// Aktif hanya jika config "AdminSecret" (env AdminSecret) diisi; tanpa itu admin terbuka seperti di laptop.
///
/// Setelah kunci benar, perangkat mendapat cookie berisi token bertanda tangan HMAC (bukan kuncinya sendiri)
/// yang berlaku <see cref="TokenLifetime"/>. Mengganti AdminSecret otomatis membatalkan semua token lama.
/// </summary>
sealed class AdminAuth
{
    public const int MinSecretLength = 16;
    public const string CookieName = "photobox_admin";
    // Cookie biasa (bisa dibaca JavaScript) hanya sebagai penanda untuk menampilkan tombol "Keluar".
    public const string SignedInCookieName = "photobox_signed_in";
    private static readonly TimeSpan TokenLifetime = TimeSpan.FromDays(30);

    // Pembatas tebak-tebakan: setelah MaxFailures salah dalam FailureWindow, login dikunci sementara.
    private const int MaxFailures = 10;
    private static readonly TimeSpan FailureWindow = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan FailureDelay = TimeSpan.FromSeconds(1);

    private readonly byte[]? _secretHash;
    private readonly byte[]? _signingKey;
    private readonly Lock _lock = new();
    private readonly Queue<DateTime> _failures = new();

    public AdminAuth(string? secret)
    {
        if (string.IsNullOrEmpty(secret)) return;
        if (secret.Length < MinSecretLength)
            throw new InvalidOperationException(
                $"AdminSecret terlalu pendek ({secret.Length} karakter). Minimal {MinSecretLength} karakter acak.");
        _secretHash = SHA256.HashData(Encoding.UTF8.GetBytes(secret));
        _signingKey = SHA256.HashData(Encoding.UTF8.GetBytes("photobox-admin-token-v1:" + secret));
    }

    public bool Enabled => _secretHash is not null;

    public bool IsAuthenticated(HttpContext ctx)
    {
        if (!Enabled) return true;
        var token = ctx.Request.Cookies[CookieName];
        if (string.IsNullOrEmpty(token)) return false;
        var dot = token.IndexOf('.');
        if (dot <= 0 || !long.TryParse(token.AsSpan(0, dot), out var expires)) return false;
        if (DateTimeOffset.UtcNow.ToUnixTimeSeconds() > expires) return false;
        var expected = Sign(expires);
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(token), Encoding.ASCII.GetBytes(expected));
    }

    public enum LoginResult { Ok, Wrong, Locked }

    public async Task<LoginResult> TryLoginAsync(HttpContext ctx, string? attempt)
    {
        if (IsLocked()) return LoginResult.Locked;

        var attemptHash = SHA256.HashData(Encoding.UTF8.GetBytes(attempt ?? ""));
        if (CryptographicOperations.FixedTimeEquals(attemptHash, _secretHash!))
        {
            var expires = DateTimeOffset.UtcNow.Add(TokenLifetime);
            var secure = IsHttps(ctx);
            ctx.Response.Cookies.Append(CookieName, Sign(expires.ToUnixTimeSeconds()), new CookieOptions
            {
                HttpOnly = true,
                Secure = secure,
                SameSite = SameSiteMode.Strict,
                Expires = expires,
                Path = "/",
            });
            ctx.Response.Cookies.Append(SignedInCookieName, "1", new CookieOptions
            {
                HttpOnly = false,
                Secure = secure,
                SameSite = SameSiteMode.Strict,
                Expires = expires,
                Path = "/",
            });
            return LoginResult.Ok;
        }

        lock (_lock) _failures.Enqueue(DateTime.UtcNow);
        await Task.Delay(FailureDelay);
        return IsLocked() ? LoginResult.Locked : LoginResult.Wrong;
    }

    public static void Logout(HttpContext ctx)
    {
        ctx.Response.Cookies.Delete(CookieName, new CookieOptions { Path = "/" });
        ctx.Response.Cookies.Delete(SignedInCookieName, new CookieOptions { Path = "/" });
    }

    private bool IsLocked()
    {
        lock (_lock)
        {
            var cutoff = DateTime.UtcNow - FailureWindow;
            while (_failures.Count > 0 && _failures.Peek() < cutoff) _failures.Dequeue();
            return _failures.Count >= MaxFailures;
        }
    }

    private string Sign(long expires)
    {
        var mac = HMACSHA256.HashData(_signingKey!, Encoding.ASCII.GetBytes($"v1.{expires}"));
        return $"{expires}.{Convert.ToBase64String(mac).TrimEnd('=').Replace('+', '-').Replace('/', '_')}";
    }

    // Di VPS, HTTPS diterminasi oleh Caddy; ia mengirim X-Forwarded-Proto. Hanya dipakai untuk flag Secure cookie.
    private static bool IsHttps(HttpContext ctx) =>
        ctx.Request.IsHttps || string.Equals(ctx.Request.Headers["X-Forwarded-Proto"], "https", StringComparison.OrdinalIgnoreCase);

    public static string LoginPage(string? message) => $$"""
        <!doctype html>
        <html lang="id">
        <head>
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <meta name="robots" content="noindex, nofollow">
        <meta name="theme-color" content="#0c1612">
        <title>Masuk · Photobox</title>
        {{Brand.FaviconLink}}
        <style>
          * { box-sizing: border-box; }
          body {
            margin: 0; min-height: 100vh; display: flex; align-items: center; justify-content: center; padding: 24px;
            background: #0c1612; color: #f4f1ea; font-family: system-ui, -apple-system, "Segoe UI", Roboto, sans-serif;
          }
          form {
            width: 100%; max-width: 420px; padding: 36px 32px; border-radius: 20px;
            background: #13211b; border: 1px solid rgba(244,241,234,.1);
          }
          .eyebrow { margin: 0; font-size: .75rem; font-weight: 700; letter-spacing: .2em; text-transform: uppercase; color: #c9a45c; }
          h1 { margin: 8px 0 8px; font-size: 1.6rem; }
          p { margin: 0 0 24px; color: #a3aea8; line-height: 1.5; }
          input {
            width: 100%; min-height: 56px; padding: 0 16px; border-radius: 12px; font: inherit; font-size: 1.1rem;
            border: 1px solid rgba(244,241,234,.22); background: #0c1612; color: #f4f1ea;
          }
          input:focus { outline: none; border-color: #c9a45c; }
          button {
            width: 100%; min-height: 56px; margin-top: 16px; border: none; border-radius: 12px;
            background: #c9a45c; color: #1a1408; font: inherit; font-size: 1.1rem; font-weight: 700; cursor: pointer;
          }
          .error { margin: 16px 0 0; color: #e3928c; }
        </style>
        </head>
        <body>
          <form method="post" action="/login" autocomplete="off">
            <p class="eyebrow">Photobox · Operator</p>
            <h1>Masukkan kunci</h1>
            <p>Perangkat ini perlu kunci sekali saja. Setelah itu photobox langsung terbuka selama 30 hari.</p>
            <input type="password" name="secret" placeholder="Kunci admin" required autofocus>
            <button type="submit">Masuk</button>
            {{(message is null ? "" : $"<p class=\"error\">{WebUtility.HtmlEncode(message)}</p>")}}
          </form>
        </body>
        </html>
        """;
}
