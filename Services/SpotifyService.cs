using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace CatalogoMusicas.Services
{
    public class SpotifyService
    {
        private readonly IHttpClientFactory _httpFactory;
        private readonly IConfiguration _config;
        private readonly SemaphoreSlim _tokenLock = new(1, 1);

        private string? _token;
        private DateTime _tokenExpiraEm;

        public SpotifyService(IHttpClientFactory httpFactory, IConfiguration config)
        {
            _httpFactory = httpFactory;
            _config = config;
        }

        private async Task<string> ObterTokenAsync()
        {
            if (_token != null && DateTime.UtcNow < _tokenExpiraEm)
                return _token;

            await _tokenLock.WaitAsync();
            try
            {
                if (_token != null && DateTime.UtcNow < _tokenExpiraEm)
                    return _token;

                var credenciais = Convert.ToBase64String(Encoding.UTF8.GetBytes(
                    $"{_config["Spotify:ClientId"]}:{_config["Spotify:ClientSecret"]}"));

                var req = new HttpRequestMessage(HttpMethod.Post, "https://accounts.spotify.com/api/token")
                {
                    Content = new FormUrlEncodedContent(new Dictionary<string, string>
                    {
                        ["grant_type"] = "client_credentials"
                    })
                };
                req.Headers.Authorization = new AuthenticationHeaderValue("Basic", credenciais);

                var http = _httpFactory.CreateClient();
                var resp = await http.SendAsync(req);
                resp.EnsureSuccessStatusCode();

                using var json = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                _token = json.RootElement.GetProperty("access_token").GetString()!;
                var expiraEmSegundos = json.RootElement.GetProperty("expires_in").GetInt32();
                _tokenExpiraEm = DateTime.UtcNow.AddSeconds(expiraEmSegundos - 60);

                return _token;
            }
            finally
            {
                _tokenLock.Release();
            }
        }

        public async Task<List<SpotifyBuscaItemDTO>> BuscarFaixasAsync(string texto, int offset = 0)
        {
            var token = await ObterTokenAsync();
            var url = $"https://api.spotify.com/v1/search?type=track&limit=10&offset={offset}" +
                      $"&q={Uri.EscapeDataString(texto)}";

            var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            var http = _httpFactory.CreateClient();
            var resp = await http.SendAsync(req);
            resp.EnsureSuccessStatusCode();

            using var json = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            var items = json.RootElement.GetProperty("tracks").GetProperty("items");

            var resultado = new List<SpotifyBuscaItemDTO>();

            foreach (var item in items.EnumerateArray())
            {
                var albumEl = item.GetProperty("album");
                string? capaUrl = null;
                if (albumEl.TryGetProperty("images", out var imgs) && imgs.GetArrayLength() > 0)
                {
                    capaUrl = imgs[0].GetProperty("url").GetString();
                }

                var nomesArtistas = new List<string>();
                foreach (var art in item.GetProperty("artists").EnumerateArray())
                {
                    nomesArtistas.Add(art.GetProperty("name").GetString()!);
                }

                resultado.Add(new SpotifyBuscaItemDTO(
                    SpotifyTrackId: item.GetProperty("id").GetString()!,
                    Titulo: item.GetProperty("name").GetString()!,
                    Artistas: string.Join(", ", nomesArtistas),
                    Album: albumEl.GetProperty("name").GetString()!,
                    CapaUrl: capaUrl,
                    DuracaoMs: item.GetProperty("duration_ms").GetInt32()
                ));
            }

            return resultado;
        }

        public async Task<SpotifyTrackInfo?> ObterFaixaPorIdAsync(string spotifyTrackId)
        {
            var token = await ObterTokenAsync();
            var url = $"https://api.spotify.com/v1/tracks/{Uri.EscapeDataString(spotifyTrackId)}";

            var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            var http = _httpFactory.CreateClient();
            var resp = await http.SendAsync(req);
            if (!resp.IsSuccessStatusCode)
                return null;

            using var json = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            var root = json.RootElement;

            var albumEl = root.GetProperty("album");
            string? releaseDateStr = albumEl.GetProperty("release_date").GetString();
            string? precision = albumEl.GetProperty("release_date_precision").GetString();
            DateOnly? dataLancamento = ConverterDataSpotify(releaseDateStr, precision);

            string? capaUrl = null;
            if (albumEl.TryGetProperty("images", out var imagesEl) && imagesEl.GetArrayLength() > 0)
            {
                capaUrl = imagesEl[0].GetProperty("url").GetString();
            }

            var artistasBase = new List<(string SpotifyId, string Nome)>();
            foreach (var artEl in root.GetProperty("artists").EnumerateArray())
            {
                artistasBase.Add((
                    artEl.GetProperty("id").GetString()!,
                    artEl.GetProperty("name").GetString()!
                ));
            }

            var imagensPorArtista = await ObterImagensArtistasAsync(artistasBase.Select(a => a.SpotifyId));

            var artistas = artistasBase
                .Select(a => (a.SpotifyId, a.Nome, imagensPorArtista.GetValueOrDefault(a.SpotifyId)))
                .ToList();

            return new SpotifyTrackInfo(
                SpotifyId: root.GetProperty("id").GetString()!,
                Titulo: root.GetProperty("name").GetString()!,
                DuracaoMs: root.GetProperty("duration_ms").GetInt32(),
                AlbumSpotifyId: albumEl.GetProperty("id").GetString()!,
                AlbumTitulo: albumEl.GetProperty("name").GetString()!,
                AlbumDataLancamento: dataLancamento,
                AlbumDataPrecisao: precision,
                AlbumCapaUrl: capaUrl,
                Artistas: artistas
            );
        }

        public async Task<Dictionary<string, string?>> ObterImagensArtistasAsync(IEnumerable<string> spotifyIds)
        {
            var resultado = new Dictionary<string, string?>(StringComparer.Ordinal);
            var idsUnicos = spotifyIds
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Distinct(StringComparer.Ordinal)
                .ToList();

            if (idsUnicos.Count == 0)
                return resultado;

            try
            {
                var token = await ObterTokenAsync();

                foreach (var lote in idsUnicos.Chunk(50))
                {
                    var idsParam = string.Join(",", lote.Select(Uri.EscapeDataString));
                    var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.spotify.com/v1/artists?ids={idsParam}");
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

                    var http = _httpFactory.CreateClient();
                    var resp = await http.SendAsync(req);
                    if (!resp.IsSuccessStatusCode)
                        continue;

                    using var json = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                    if (!json.RootElement.TryGetProperty("artists", out var artistsEl))
                        continue;

                    foreach (var artEl in artistsEl.EnumerateArray())
                    {
                        if (artEl.ValueKind != JsonValueKind.Object)
                            continue;

                        var id = artEl.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                        if (string.IsNullOrWhiteSpace(id))
                            continue;

                        string? imgUrl = null;
                        if (artEl.TryGetProperty("images", out var imgsEl) && imgsEl.GetArrayLength() > 0)
                        {
                            imgUrl = imgsEl[0].GetProperty("url").GetString();
                        }

                        resultado[id] = imgUrl;
                    }
                }
            }
            catch
            {
                // Ignora falhas de rede/Spotify para não bloquear importação ou startup
            }

            return resultado;
        }

        private static DateOnly? ConverterDataSpotify(string? releaseDate, string? precision)
        {
            if (string.IsNullOrWhiteSpace(releaseDate))
                return null;

            string dataCompleta = precision switch
            {
                "year" => $"{releaseDate}-01-01",
                "month" => $"{releaseDate}-01",
                _ => releaseDate
            };

            if (DateOnly.TryParse(dataCompleta, out var data) && data >= new DateOnly(1900, 1, 1))
                return data;

            return null;
        }
    }

    public record SpotifyTrackInfo(
        string SpotifyId,
        string Titulo,
        int DuracaoMs,
        string AlbumSpotifyId,
        string AlbumTitulo,
        DateOnly? AlbumDataLancamento,
        string? AlbumDataPrecisao,
        string? AlbumCapaUrl,
        List<(string SpotifyId, string Nome, string? ImagemUrl)> Artistas
    );

    public record SpotifyBuscaItemDTO(
    string SpotifyTrackId,
    string Titulo,
    string Artistas,
    string Album,
    string? CapaUrl,
    int DuracaoMs
);
}