using System.Text;

/// <summary>
/// Ikon tab untuk halaman yang dibuat server (halaman tamu /p /s dan halaman login admin).
/// Ditanam sebagai data URI karena port publik tidak boleh menyajikan file lain, dan halaman login
/// belum boleh membuka file statis. Harus sama dengan web/public/favicon.svg.
/// </summary>
static class Brand
{
    private const string FaviconSvg =
        """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 64 64"><rect width="64" height="64" rx="14" fill="#0c1612"/><path d="M12 24h5l3-5h24l3 5h5a4 4 0 0 1 4 4v20a4 4 0 0 1-4 4H12a4 4 0 0 1-4-4V28a4 4 0 0 1 4-4z" fill="#c9a45c"/><circle cx="32" cy="37" r="11" fill="#0c1612"/><path d="M32 29.5l1.82 4.99 5.31.19-4.18 3.28 1.46 5.11L32 40.1l-4.41 2.97 1.46-5.11-4.18-3.28 5.31-.19z" fill="#f4f1ea"/></svg>""";

    public static readonly string FaviconLink =
        $"""<link rel="icon" type="image/svg+xml" href="data:image/svg+xml;base64,{Convert.ToBase64String(Encoding.UTF8.GetBytes(FaviconSvg))}">""";
}
