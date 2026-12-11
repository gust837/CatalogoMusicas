using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using CatalogoMusicas.BdContextCatalogo;
using CatalogoMusicas.DTOs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace CatalogoMusicas.Services
{
    public class LetraService
    {
        private static readonly MemoryCacheEntryOptions OpcoesCacheLetra = new MemoryCacheEntryOptions()
            .SetSize(1)
            .SetSlidingExpiration(TimeSpan.FromHours(6))
            .SetAbsoluteExpiration(TimeSpan.FromHours(24));

        private readonly HttpClient _http;
        private readonly IConfiguration _config;
        private readonly IMemoryCache _cache;
        private readonly CatalogoContext _context;

        public LetraService(HttpClient http, IConfiguration config, IMemoryCache cache, CatalogoContext context)
        {
            _http = http;
            _config = config;
            _cache = cache;
            _context = context;
        }

        private static string ChaveCache(int musicaId) => $"letra_musica_{musicaId}";

        public async Task<LetraRespostaDTO> ObterLetraAsync(
            int musicaId,
            string titulo,
            string artista,
            string? albumTitulo = null,
            int duracaoMs = 0)
        {
            if (_cache.TryGetValue(ChaveCache(musicaId), out LetraRespostaDTO? letraEmCache) && letraEmCache != null)
                return letraEmCache;

            // 1. Consulta o banco antes de chamar APIs externas
            var salvoNoBanco = await _context.Musicas
                .AsNoTracking()
                .Where(m => m.Id == musicaId)
                .Select(m => new
                {
                    m.YoutubeVideoId,
                    m.LetraOriginal,
                    m.LrcSincronizado,
                    m.TraducaoPortugues
                })
                .FirstOrDefaultAsync();

            string? letraOriginal = salvoNoBanco?.LetraOriginal;
            string? lrcSincronizado = salvoNoBanco?.LrcSincronizado;
            string? youtubeId = salvoNoBanco?.YoutubeVideoId;
            string? traducaoPortugues = salvoNoBanco?.TraducaoPortugues;
            var youtubeCandidatos = new List<string>();
            if (!string.IsNullOrWhiteSpace(youtubeId))
                youtubeCandidatos.Add(youtubeId);

            bool precisaBuscarLetra = string.IsNullOrWhiteSpace(letraOriginal) && string.IsNullOrWhiteSpace(lrcSincronizado);
            bool precisaBuscarYoutube = string.IsNullOrWhiteSpace(youtubeId);

            if (precisaBuscarLetra || precisaBuscarYoutube)
            {
                string tituloLimpo = LimparTituloSpotify(titulo);
                int duracaoSegundos = duracaoMs > 0 ? (int)Math.Round(duracaoMs / 1000.0) : 0;

                Task<(string? LetraPura, string? LrcSincronizado)>? tarefaLrclib = precisaBuscarLetra
                    ? BuscarNaLrclibAsync(tituloLimpo, artista, albumTitulo, duracaoSegundos)
                    : null;

                Task<List<string>>? tarefaYoutube = precisaBuscarYoutube
                    ? BuscarYoutubeCandidatosAsync(tituloLimpo, artista, duracaoSegundos)
                    : null;

                if (tarefaLrclib != null && tarefaYoutube != null)
                    await Task.WhenAll(tarefaLrclib, tarefaYoutube);

                bool houveNovosDados = false;

                if (tarefaLrclib != null)
                {
                    var (novaLetra, novoLrc) = await tarefaLrclib;
                    if (!string.IsNullOrWhiteSpace(novaLetra))
                    {
                        letraOriginal = novaLetra;
                        houveNovosDados = true;
                    }
                    if (!string.IsNullOrWhiteSpace(novoLrc))
                    {
                        lrcSincronizado = novoLrc;
                        houveNovosDados = true;
                    }
                }

                if (tarefaYoutube != null)
                {
                    var candidatos = await tarefaYoutube;
                    if (candidatos.Count > 0)
                    {
                        youtubeCandidatos = candidatos;
                        youtubeId = candidatos[0];
                        houveNovosDados = true;
                    }
                }

                // Persiste no banco para nunca mais repetir chamadas à YouTube API / LRCLIB para esta faixa
                if (houveNovosDados)
                {
                    await _context.Musicas
                        .Where(m => m.Id == musicaId)
                        .ExecuteUpdateAsync(s => s
                            .SetProperty(m => m.YoutubeVideoId, youtubeId)
                            .SetProperty(m => m.LetraOriginal, letraOriginal)
                            .SetProperty(m => m.LrcSincronizado, lrcSincronizado));
                }
            }

            var linhas = ConverterLrcParaLinhas(lrcSincronizado);

            string? textoBase = letraOriginal;
            if (string.IsNullOrWhiteSpace(textoBase) && linhas.Count > 0)
            {
                textoBase = string.Join("\n", linhas.Select(l => l.Texto));
            }

            var resultado = new LetraRespostaDTO
            {
                MusicaId = musicaId,
                Titulo = titulo,
                Artista = artista,
                YoutubeVideoId = youtubeId,
                YoutubeCandidatos = youtubeCandidatos,
                TemSincronia = linhas.Count > 0,
                LetraOriginal = textoBase,
                TraducaoPortugues = traducaoPortugues,
                LinhasSincronizadas = linhas
            };

            if (resultado.LetraOriginal != null || resultado.LinhasSincronizadas.Count > 0 || resultado.YoutubeVideoId != null)
            {
                _cache.Set(ChaveCache(musicaId), resultado, OpcoesCacheLetra);
            }

            return resultado;
        }

        public async Task<string?> ObterTraducaoAsync(
            int musicaId,
            string titulo,
            string artista,
            string? albumTitulo = null,
            int duracaoMs = 0)
        {
            var dadosLetra = await ObterLetraAsync(musicaId, titulo, artista, albumTitulo, duracaoMs);

            if (!string.IsNullOrWhiteSpace(dadosLetra.TraducaoPortugues))
                return dadosLetra.TraducaoPortugues;

            string tituloLimpo = LimparTituloSpotify(titulo);
            string? textoParaTraduzir = dadosLetra.LinhasSincronizadas.Count > 0
                ? string.Join("\n", dadosLetra.LinhasSincronizadas.Select(l => string.IsNullOrWhiteSpace(l.Texto) ? "♪" : l.Texto))
                : dadosLetra.LetraOriginal;

            string? traducao = await TraduzirComGeminiAsync(textoParaTraduzir, tituloLimpo, artista);

            if (!string.IsNullOrWhiteSpace(traducao))
            {
                dadosLetra.TraducaoPortugues = traducao;
                _cache.Set(ChaveCache(musicaId), dadosLetra, OpcoesCacheLetra);

                await _context.Musicas
                    .Where(m => m.Id == musicaId)
                    .ExecuteUpdateAsync(s => s.SetProperty(m => m.TraducaoPortugues, traducao));
            }

            return traducao;
        }

        private async Task<(string? LetraPura, string? LrcSincronizado)> BuscarNaLrclibAsync(
            string titulo,
            string artista,
            string? album,
            int duracaoSegundos)
        {
            try
            {
                var urlGet = $"https://lrclib.net/api/get?track_name={Uri.EscapeDataString(titulo)}&artist_name={Uri.EscapeDataString(artista)}";
                if (!string.IsNullOrWhiteSpace(album) && duracaoSegundos > 0)
                {
                    urlGet += $"&album_name={Uri.EscapeDataString(album)}&duration={duracaoSegundos}";
                }

                var resultadoGet = await TentarGetLrclibAsync(urlGet, duracaoSegundos);
                if (resultadoGet.LrcSincronizado != null)
                    return resultadoGet;

                var urlGetSimples = $"https://lrclib.net/api/get?track_name={Uri.EscapeDataString(titulo)}&artist_name={Uri.EscapeDataString(artista)}";
                var resultadoGetSimples = await TentarGetLrclibAsync(urlGetSimples, duracaoSegundos);
                if (resultadoGetSimples.LrcSincronizado != null)
                    return resultadoGetSimples;

                var fallbackPlain = resultadoGet.LetraPura ?? resultadoGetSimples.LetraPura;

                // Tenta busca estruturada e, se não achar sincronizada, busca livre (?q=) — ajuda muito em músicas brasileiras
                string[] urlsBusca =
                [
                    $"https://lrclib.net/api/search?track_name={Uri.EscapeDataString(titulo)}&artist_name={Uri.EscapeDataString(artista)}",
                    $"https://lrclib.net/api/search?q={Uri.EscapeDataString($"{titulo} {artista}")}"
                ];

                string? melhorPlain = fallbackPlain;
                string? melhorSynced = null;
                double menorDiferenca = double.MaxValue;

                foreach (var urlSearch in urlsBusca)
                {
                    var req = new HttpRequestMessage(HttpMethod.Get, urlSearch);
                    req.Headers.UserAgent.ParseAdd("CatalogoMusicasSenai/1.0");

                    var resp = await _http.SendAsync(req);
                    if (!resp.IsSuccessStatusCode)
                        continue;

                    using var json = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                    var array = json.RootElement;

                    if (array.ValueKind != JsonValueKind.Array || array.GetArrayLength() == 0)
                        continue;

                    foreach (var item in array.EnumerateArray())
                    {
                        string? plain = item.TryGetProperty("plainLyrics", out var p) ? p.GetString() : null;
                        string? synced = item.TryGetProperty("syncedLyrics", out var s) ? s.GetString() : null;

                        if (melhorPlain == null && !string.IsNullOrWhiteSpace(plain))
                            melhorPlain = plain;

                        if (string.IsNullOrWhiteSpace(synced))
                            continue;

                        double duracaoItem = item.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number
                            ? d.GetDouble()
                            : 0;

                        double diferenca = duracaoSegundos > 0 && duracaoItem > 0
                            ? Math.Abs(duracaoItem - duracaoSegundos)
                            : 0;

                        if (diferenca < menorDiferenca)
                        {
                            menorDiferenca = diferenca;
                            melhorPlain = plain ?? melhorPlain;
                            melhorSynced = synced;
                        }
                    }

                    // Se já achou uma sincronizada com diferença <= 3s, não precisa da 2ª busca
                    if (melhorSynced != null && menorDiferenca <= 3)
                        break;
                }

                return (melhorPlain, melhorSynced);
            }
            catch
            {
                return (null, null);
            }
        }

        private async Task<(string? LetraPura, string? LrcSincronizado)> TentarGetLrclibAsync(string url, int duracaoSegundos = 0)
        {
            var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.UserAgent.ParseAdd("CatalogoMusicasSenai/1.0");

            var resp = await _http.SendAsync(req);
            if (!resp.IsSuccessStatusCode)
                return (null, null);

            using var json = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            var root = json.RootElement;

            if (duracaoSegundos > 0 && root.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number)
            {
                if (Math.Abs(d.GetDouble() - duracaoSegundos) > 3)
                    return (null, null);
            }

            string? plain = root.TryGetProperty("plainLyrics", out var p) ? p.GetString() : null;
            string? synced = root.TryGetProperty("syncedLyrics", out var s) ? s.GetString() : null;

            return (plain, synced);
        }

        public async Task<List<string>> ObterYoutubeAlternativosAsync(
            int musicaId,
            string titulo,
            string artista,
            int duracaoMs,
            IEnumerable<string> excluirIds)
        {
            var excluidos = new HashSet<string>(
                excluirIds.Where(id => !string.IsNullOrWhiteSpace(id)),
                StringComparer.Ordinal);

            string tituloLimpo = LimparTituloSpotify(titulo);
            int duracaoSegundos = duracaoMs > 0 ? (int)Math.Round(duracaoMs / 1000.0) : 0;

            var candidatos = await BuscarYoutubeCandidatosAsync(
                tituloLimpo,
                artista,
                duracaoSegundos,
                modoAlternativo: true);

            var filtrados = candidatos
                .Where(id => !excluidos.Contains(id))
                .Distinct(StringComparer.Ordinal)
                .ToList();

            if (filtrados.Count > 0)
            {
                await _context.Musicas
                    .Where(m => m.Id == musicaId)
                    .ExecuteUpdateAsync(s => s.SetProperty(m => m.YoutubeVideoId, filtrados[0]));

                if (_cache.TryGetValue(ChaveCache(musicaId), out LetraRespostaDTO? emCache) && emCache != null)
                {
                    emCache.YoutubeVideoId = filtrados[0];
                    emCache.YoutubeCandidatos = filtrados;
                    _cache.Set(ChaveCache(musicaId), emCache, OpcoesCacheLetra);
                }
            }

            return filtrados;
        }

        private async Task<List<string>> BuscarYoutubeCandidatosAsync(
            string titulo,
            string artista,
            int duracaoSegundos,
            bool modoAlternativo = false)
        {
            var candidatos = new List<string>();
            try
            {
                // 1. Se YouTube:ApiKey estiver configurada, usa a YouTube Data API v3 oficial
                //    e ranqueia os 5 resultados pela duração real (evita Shorts, prévias, medleys e covers)
                string? youtubeApiKey = _config["YouTube:ApiKey"];
                if (!string.IsNullOrWhiteSpace(youtubeApiKey))
                {
                    var termo = modoAlternativo
                        ? $"{artista} {titulo} letra"
                        : $"{artista} {titulo}";
                    var query = Uri.EscapeDataString(termo);
                    var apiUrl = $"https://www.googleapis.com/youtube/v3/search?part=snippet&type=video&videoEmbeddable=true&maxResults=5&q={query}&key={youtubeApiKey}";

                    var resp = await _http.GetAsync(apiUrl);
                    if (resp.IsSuccessStatusCode)
                    {
                        var encontrados = new List<(string Id, string TituloVideo, string Canal)>();
                        using (var json = JsonDocument.Parse(await resp.Content.ReadAsStringAsync()))
                        {
                            if (json.RootElement.TryGetProperty("items", out var items))
                            {
                                foreach (var item in items.EnumerateArray())
                                {
                                    if (!item.TryGetProperty("id", out var idEl) ||
                                        !idEl.TryGetProperty("videoId", out var videoIdEl))
                                        continue;

                                    var idOficial = videoIdEl.GetString();
                                    if (string.IsNullOrWhiteSpace(idOficial))
                                        continue;

                                    string tituloVid = string.Empty;
                                    string canalVid = string.Empty;
                                    if (item.TryGetProperty("snippet", out var snip))
                                    {
                                        tituloVid = snip.TryGetProperty("title", out var tEl) ? (tEl.GetString() ?? "") : "";
                                        canalVid = snip.TryGetProperty("channelTitle", out var cEl) ? (cEl.GetString() ?? "") : "";
                                    }

                                    if (encontrados.All(e => e.Id != idOficial))
                                        encontrados.Add((idOficial, tituloVid, canalVid));
                                }
                            }
                        }

                        if (encontrados.Count > 0)
                        {
                            var ranqueados = await RanquearVideosPorDuracaoAsync(
                                encontrados,
                                titulo,
                                artista,
                                duracaoSegundos,
                                youtubeApiKey);

                            if (ranqueados.Count > 0)
                                return ranqueados;

                            return encontrados.Select(e => e.Id).ToList();
                        }
                    }
                }

                // 2. Fallback para desenvolvimento enquanto YouTube:ApiKey não está configurada
                string[] buscas = modoAlternativo
                    ? [$"{artista} {titulo} lyrics", $"{artista} {titulo} letra"]
                    : [$"\"Provided to YouTube\" {artista} {titulo}", $"{artista} {titulo} official audio", $"{artista} {titulo} lyrics"];

                foreach (var busca in buscas)
                {
                    var url = $"https://www.youtube.com/results?search_query={Uri.EscapeDataString(busca)}";
                    var html = await _http.GetStringAsync(url);

                    var matches = Regex.Matches(
                        html,
                        @"""videoRenderer"":\{""videoId"":""(?<id>[a-zA-Z0-9_-]{11})"".*?""lengthText"":\{.*?""simpleText"":""(?<len>\d+:\d{2})""\}");

                    foreach (Match m in matches.Take(6))
                    {
                        string id = m.Groups["id"].Value;
                        int segundosVideo = ConverterMinutosSegundos(m.Groups["len"].Value);

                        if (duracaoSegundos > 0 && Math.Abs(segundosVideo - duracaoSegundos) > 45)
                            continue;

                        if (!candidatos.Contains(id))
                            candidatos.Add(id);

                        if (candidatos.Count >= 5)
                            return candidatos;
                    }
                }

                return candidatos;
            }
            catch
            {
                return candidatos;
            }
        }

        private async Task<List<string>> RanquearVideosPorDuracaoAsync(
            List<(string Id, string TituloVideo, string Canal)> encontrados,
            string tituloEsperado,
            string artistaEsperado,
            int duracaoEsperadaSegundos,
            string youtubeApiKey)
        {
            try
            {
                var idsParam = string.Join(",", encontrados.Select(e => Uri.EscapeDataString(e.Id)));
                var url = $"https://www.googleapis.com/youtube/v3/videos?part=contentDetails,status&id={idsParam}&key={youtubeApiKey}";

                var resp = await _http.GetAsync(url);
                if (!resp.IsSuccessStatusCode)
                    return encontrados.Select(e => e.Id).ToList();

                var detalhes = new Dictionary<string, (int DuracaoSegundos, bool Embeddable)>(StringComparer.Ordinal);
                using (var json = JsonDocument.Parse(await resp.Content.ReadAsStringAsync()))
                {
                    if (json.RootElement.TryGetProperty("items", out var items))
                    {
                        foreach (var item in items.EnumerateArray())
                        {
                            var id = item.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                            if (string.IsNullOrWhiteSpace(id))
                                continue;

                            bool embeddable = true;
                            if (item.TryGetProperty("status", out var statusEl) &&
                                statusEl.TryGetProperty("embeddable", out var embEl) &&
                                embEl.ValueKind == JsonValueKind.False)
                            {
                                embeddable = false;
                            }

                            int duracaoSeg = 0;
                            if (item.TryGetProperty("contentDetails", out var cdEl) &&
                                cdEl.TryGetProperty("duration", out var durEl))
                            {
                                var iso = durEl.GetString();
                                if (!string.IsNullOrWhiteSpace(iso))
                                {
                                    try
                                    {
                                        duracaoSeg = (int)Math.Round(XmlConvert.ToTimeSpan(iso).TotalSeconds);
                                    }
                                    catch
                                    {
                                        duracaoSeg = 0;
                                    }
                                }
                            }

                            detalhes[id] = (duracaoSeg, embeddable);
                        }
                    }
                }

                string tituloNorm = tituloEsperado.ToLowerInvariant();
                string artistaNorm = artistaEsperado.ToLowerInvariant();

                var pontuados = new List<(string Id, double Score)>();

                foreach (var item in encontrados)
                {
                    if (detalhes.TryGetValue(item.Id, out var info) && !info.Embeddable)
                        continue;

                    int duracaoVid = detalhes.TryGetValue(item.Id, out var d) ? d.DuracaoSegundos : 0;

                    // Ignora Shorts / prévias (< 60s) quando a faixa real tem mais de 90s
                    if (duracaoEsperadaSegundos >= 90 && duracaoVid > 0 && duracaoVid < 60)
                        continue;

                    double score = 0;

                    if (duracaoEsperadaSegundos > 0 && duracaoVid > 0)
                    {
                        int dif = Math.Abs(duracaoVid - duracaoEsperadaSegundos);
                        // Quanto menor a diferença de duração em relação ao Spotify, maior a pontuação
                        score += Math.Max(-120, 100 - (dif * 2.0));
                    }

                    string tituloVidNorm = item.TituloVideo.ToLowerInvariant();
                    string canalNorm = item.Canal.ToLowerInvariant();

                    if (tituloVidNorm.Contains(tituloNorm)) score += 25;
                    if (tituloVidNorm.Contains(artistaNorm) || canalNorm.Contains(artistaNorm)) score += 20;
                    if (canalNorm.EndsWith("- topic")) score += 25;
                    if (tituloVidNorm.Contains("cover") || tituloVidNorm.Contains("karaoke") ||
                        tituloVidNorm.Contains("react") || tituloVidNorm.Contains("#shorts") ||
                        tituloVidNorm.Contains("prévia") || tituloVidNorm.Contains("previa") ||
                        tituloVidNorm.Contains("teaser") || tituloVidNorm.Contains("trecho"))
                    {
                        score -= 80;
                    }

                    pontuados.Add((item.Id, score));
                }

                return pontuados
                    .OrderByDescending(p => p.Score)
                    .Select(p => p.Id)
                    .ToList();
            }
            catch
            {
                return encontrados.Select(e => e.Id).ToList();
            }
        }

        private static int ConverterMinutosSegundos(string textoTempo)
        {
            var partes = textoTempo.Split(':');
            if (partes.Length == 2 && int.TryParse(partes[0], out int min) && int.TryParse(partes[1], out int seg))
            {
                return (min * 60) + seg;
            }
            return 0;
        }

        private async Task<string?> TraduzirComGeminiAsync(string? letraOriginal, string titulo, string artista)
        {
            if (string.IsNullOrWhiteSpace(letraOriginal))
                return null;

            string? apiKey = _config["Gemini:ApiKey"] ?? _config["Spotify:Gemini:ApiKey"];
            if (string.IsNullOrWhiteSpace(apiKey))
                return null;

            try
            {
                var prompt =
                    $"Você é um tradutor editorial de letras musicais para português do Brasil (estilo Vagalume/Genius).\n" +
                    $"Música: '{titulo}' — Artista: '{artista}'.\n\n" +
                    "Instruções:\n" +
                    "1. Se 100% da letra já estiver em português, responda única e exclusivamente: JA_EM_PORTUGUES\n" +
                    "2. Leia a letra inteira antes de traduzir para entender o tema, o peso emocional, metáforas, gírias e expressões idiomáticas.\n" +
                    "3. Traduza de forma natural e expressiva em português do Brasil, respeitando o estilo do artista — evite traduções ao pé da letra. Quando uma frase se dividir em duas linhas, mantenha o sentido fluido entre elas.\n" +
                    "4. Mantenha EXATAMENTE a mesma quantidade de linhas e quebras de linha da entrada (1 linha traduzida para cada linha original; preserve linhas com ♪).\n" +
                    "5. Retorne apenas a letra traduzida pura, sem títulos, numeração, aspas ou explicações.\n\n" +
                    letraOriginal;

                var corpo = new
                {
                    contents = new[]
                    {
                        new
                        {
                            parts = new[]
                            {
                                new { text = prompt }
                            }
                        }
                    },
                    safetySettings = new[]
                    {
                        new { category = "HARM_CATEGORY_HARASSMENT", threshold = "BLOCK_NONE" },
                        new { category = "HARM_CATEGORY_HATE_SPEECH", threshold = "BLOCK_NONE" },
                        new { category = "HARM_CATEGORY_SEXUALLY_EXPLICIT", threshold = "BLOCK_NONE" },
                        new { category = "HARM_CATEGORY_DANGEROUS_CONTENT", threshold = "BLOCK_NONE" }
                    },
                    generationConfig = new
                    {
                        temperature = 0.4,
                        thinkingConfig = new
                        {
                            thinkingBudget = 0
                        }
                    }
                };

                var jsonEnvio = JsonSerializer.Serialize(corpo);

                // Fallback automático: se o modelo principal oscilar (503/429), tenta o próximo
                string[] modelos = ["gemini-3.8-flash", "gemini-3.6-flash", "gemini-3.5-flash-lite"];

                foreach (var modelo in modelos)
                {
                    var url = $"https://generativelanguage.googleapis.com/v1beta/models/{modelo}:generateContent?key={apiKey}";
                    using var conteudo = new StringContent(jsonEnvio, Encoding.UTF8, "application/json");

                    var resp = await _http.PostAsync(url, conteudo);
                    if (!resp.IsSuccessStatusCode)
                        continue;

                    using var json = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                    if (!json.RootElement.TryGetProperty("candidates", out var candidates) ||
                        candidates.GetArrayLength() == 0 ||
                        !candidates[0].TryGetProperty("content", out var contentEl) ||
                        !contentEl.TryGetProperty("parts", out var partsEl) ||
                        partsEl.GetArrayLength() == 0 ||
                        !partsEl[0].TryGetProperty("text", out var textEl))
                    {
                        continue;
                    }

                    string? respostaTexto = textEl.GetString()?.Trim();
                    if (string.IsNullOrWhiteSpace(respostaTexto))
                        continue;

                    if (respostaTexto.Contains("JA_EM_PORTUGUES", StringComparison.OrdinalIgnoreCase))
                        return null;

                    return respostaTexto;
                }

                return null;
            }
            catch
            {
                return null;
            }
        }

        private static List<LinhaSincronizadaDTO> ConverterLrcParaLinhas(string? lrc)
        {
            var resultado = new List<LinhaSincronizadaDTO>();
            if (string.IsNullOrWhiteSpace(lrc))
                return resultado;

            var regex = new Regex(@"^\[(?<min>\d{2}):(?<seg>\d{2}\.\d{2,3})\](?<texto>.*)$");

            foreach (var linha in lrc.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var match = regex.Match(linha.Trim());
                if (!match.Success)
                    continue;

                int minutos = int.Parse(match.Groups["min"].Value);
                double segundos = double.Parse(match.Groups["seg"].Value, CultureInfo.InvariantCulture);
                string texto = match.Groups["texto"].Value.Trim();

                double totalSegundos = Math.Round((minutos * 60) + segundos, 2);
                string formatado = $"{minutos:D2}:{(int)segundos:D2}";

                resultado.Add(new LinhaSincronizadaDTO(totalSegundos, formatado, texto));
            }

            return resultado;
        }

        private static string LimparTituloSpotify(string titulo)
        {
            int indiceTraco = titulo.IndexOf(" - ", StringComparison.Ordinal);
            if (indiceTraco > 0)
                titulo = titulo[..indiceTraco];

            return titulo.Trim();
        }
    }
}