using CatalogoMusicas.BdContextCatalogo;
using CatalogoMusicas.Interfaces;
using CatalogoMusicas.Models;
using Microsoft.EntityFrameworkCore;

namespace CatalogoMusicas.Repositories
{
    public class MusicaRepository : IMusicaRepository
    {
        private readonly CatalogoContext _context;

        public MusicaRepository(CatalogoContext context)
        {
            _context = context;
        }

        public async Task Atualizar(int id, Musica musica, List<string> nomesArtistas, List<Genero> generos)
        {
            var musicaExistente = await _context.Musicas.Include(m => m.Album)
                .Include(m => m.Generos)
                .Include(m => m.MusicaArtista)
                .FirstOrDefaultAsync(m => m.Id == id && m.Ativo);

            if (musicaExistente == null)
                return;

            musicaExistente.Titulo = musica.Titulo;
            musicaExistente.Descricao = musica.Descricao;
            musicaExistente.DuracaoMs = musica.DuracaoMs;
            musicaExistente.SpotifyId = musica.SpotifyId;
            musicaExistente.AlbumId = musica.AlbumId;
            musicaExistente.AtualizadoEm = DateTime.Now;

            musicaExistente.Generos.Clear();
            foreach (var genero in generos)
            {
                musicaExistente.Generos.Add(genero);
            }

            _context.MusicaArtistas.RemoveRange(musicaExistente.MusicaArtista);
            byte ordem = 1;
            foreach (var nomeArtista in nomesArtistas.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var artista = await ObterOuCriarArtistaAsync(nomeArtista);
                musicaExistente.MusicaArtista.Add(new MusicaArtista
                {
                    MusicaId = musicaExistente.Id,
                    ArtistaId = artista.Id,
                    Ordem = ordem++
                });
            }

            await _context.SaveChangesAsync();
        }

        public async Task<Musica?> BuscarPorId(int id)
        {
            return await _context.Musicas.AsNoTracking()
                .Include(m => m.Album)
                .Include(m => m.Generos)
                .Include(m => m.MusicaArtista)
                .ThenInclude(ma => ma.Artista).FirstOrDefaultAsync(m => m.Id == id && m.Ativo);
        }

        public async Task<Musica?> BuscarPorSpotifyId(string spotifyId)
        {
            return await _context.Musicas.AsNoTracking().FirstOrDefaultAsync(m => m.SpotifyId == spotifyId);
        }

        public async Task<bool> ExistePorTituloEArtistaAsync(string titulo, string artistaPrincipal)
        {
            var tituloLimpo = titulo.Trim();
            var artistaLimpo = artistaPrincipal.Trim();
            if (string.IsNullOrWhiteSpace(tituloLimpo) || string.IsNullOrWhiteSpace(artistaLimpo))
                return false;

            return await _context.Musicas
                .AsNoTracking()
                .AnyAsync(m =>
                    m.Ativo &&
                    m.Titulo == tituloLimpo &&
                    m.MusicaArtista.Any(ma => ma.Ordem == 1 && ma.Artista.Nome == artistaLimpo));
        }

        public async Task Cadastrar(Musica musica)
        {
            await _context.Musicas.AddAsync(musica);
            await _context.SaveChangesAsync();
        }

        public async Task DeletarLogico(int id)
        {
            var musicaBuscada = await _context.Musicas.FindAsync(id);
            if (musicaBuscada != null)
            {
                musicaBuscada.Ativo = false;
                musicaBuscada.AtualizadoEm = DateTime.Now;
                await _context.SaveChangesAsync();
            }
        }

        public async Task<int> DeletarLogicoEmLote(IEnumerable<int> ids)
        {
            var idsUnicos = ids.Where(id => id > 0).Distinct().ToList();
            if (idsUnicos.Count == 0)
                return 0;

            var agora = DateTime.Now;
            return await _context.Musicas
                .Where(m => idsUnicos.Contains(m.Id) && m.Ativo)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(m => m.Ativo, false)
                    .SetProperty(m => m.AtualizadoEm, agora));
        }

        public async Task Reativar(int id, string? descricao, List<Genero> generos)
        {
            var musicaExistente = await _context.Musicas
                .Include(m => m.Generos)
                .FirstOrDefaultAsync(m => m.Id == id);

            if (musicaExistente == null)
                return;

            musicaExistente.Ativo = true;
            musicaExistente.Descricao = descricao;
            musicaExistente.YoutubeVideoId = null;
            musicaExistente.AtualizadoEm = DateTime.Now;

            musicaExistente.Generos.Clear();
            foreach (var genero in generos)
            {
                musicaExistente.Generos.Add(genero);
            }

            await _context.SaveChangesAsync();
        }

        public async Task<(List<Musica> musicas, int total)> ListarPaginado(
            int pagina = 1,
            int tamanhoPagina = 10,
            string? busca = null,
            int? generoId = null,
            string? artista = null,
            string? ordenacao = null)
        {
            if (pagina < 1) pagina = 1;
            if (tamanhoPagina < 1) tamanhoPagina = 10;
            if (tamanhoPagina > 200) tamanhoPagina = 200;

            var query = _context.Musicas.AsNoTracking()
                .Where(m => m.Ativo)
                .Include(m => m.Album)
                .Include(m => m.Generos)
                .Include(m => m.MusicaArtista)
                    .ThenInclude(ma => ma.Artista)
                .AsSplitQuery()
                .AsQueryable();

            if (!string.IsNullOrWhiteSpace(busca))
            {
                var termo = busca.Trim();
                query = query.Where(m =>
                    m.Titulo.Contains(termo) ||
                    (m.Album != null && m.Album.Titulo.Contains(termo)) ||
                    m.MusicaArtista.Any(ma => ma.Artista.Nome.Contains(termo)) ||
                    m.Generos.Any(g => g.Nome.Contains(termo)));
            }

            if (generoId.HasValue && generoId.Value > 0)
            {
                query = query.Where(m => m.Generos.Any(g => g.Id == generoId.Value));
            }

            if (!string.IsNullOrWhiteSpace(artista))
            {
                var artistaLimpo = artista.Trim();
                query = query.Where(m => m.MusicaArtista.Any(ma => ma.Artista.Nome == artistaLimpo));
            }

            int total = await query.CountAsync();

            var queryOrdenada = (ordenacao ?? "recente").Trim().ToLowerInvariant() switch
            {
                "titulo" => query.OrderBy(m => m.Titulo).ThenBy(m => m.Id),
                "ano" => query.OrderByDescending(m => m.Album != null ? m.Album.DataLancamento : null)
                              .ThenBy(m => m.Titulo)
                              .ThenBy(m => m.Id),
                _ => query.OrderByDescending(m => m.Id)
            };

            var itens = await queryOrdenada
                .Skip((pagina - 1) * tamanhoPagina)
                .Take(tamanhoPagina)
                .ToListAsync();

            return (itens, total);
        }

        public async Task<Albun> ObterOuCriarAlbumAsync(string titulo, string? spotifyId, DateOnly? dataLancamento, string? precisao, string? capaUrl)
        {
            Albun? album = null;
            var tituloLimpo = titulo.Trim();

            if (!string.IsNullOrWhiteSpace(spotifyId))
            {
                album = await _context.Albuns.FirstOrDefaultAsync(a => a.SpotifyId == spotifyId);
            }
            else
            {
                album = await _context.Albuns.FirstOrDefaultAsync(a => a.SpotifyId == null && a.Titulo == tituloLimpo);
            }

            if (album != null)
            {
                if (string.IsNullOrWhiteSpace(album.CapaUrl) && !string.IsNullOrWhiteSpace(capaUrl))
                {
                    album.CapaUrl = capaUrl;
                    album.AtualizadoEm = DateTime.Now;
                    await _context.SaveChangesAsync();
                }
                return album;
            }

            album = new Albun
            {
                Titulo = tituloLimpo,
                SpotifyId = string.IsNullOrWhiteSpace(spotifyId) ? null : spotifyId,
                DataLancamento = dataLancamento,
                DataLancamentoPrecisao = precisao,
                CapaUrl = capaUrl,
                CriadoEm = DateTime.Now
            };

            await _context.Albuns.AddAsync(album);
            await _context.SaveChangesAsync();
            return album;
        }

        public async Task<Artista> ObterOuCriarArtistaAsync(string nome, string? spotifyId = null, string? imageUrl = null)
        {
            Artista? artista = null;
            var nomeLimpo = nome.Trim();

            if (!string.IsNullOrWhiteSpace(spotifyId))
            {
                artista = await _context.Artistas.FirstOrDefaultAsync(a => a.SpotifyId == spotifyId);
            }
            else
            {
                artista = await _context.Artistas.FirstOrDefaultAsync(a => a.SpotifyId == null && a.Nome == nomeLimpo);
            }

            if (artista != null)
            {
                bool alterado = false;
                if (!string.IsNullOrWhiteSpace(spotifyId) && string.IsNullOrWhiteSpace(artista.SpotifyId))
                {
                    artista.SpotifyId = spotifyId;
                    alterado = true;
                }
                if (string.IsNullOrWhiteSpace(artista.ImagemUrl) && !string.IsNullOrWhiteSpace(imageUrl))
                {
                    artista.ImagemUrl = imageUrl;
                    alterado = true;
                }
                if (alterado)
                {
                    artista.AtualizadoEm = DateTime.Now;
                    await _context.SaveChangesAsync();
                }
                return artista;
            }

            artista = new Artista
            {
                Nome = nomeLimpo,
                SpotifyId = string.IsNullOrWhiteSpace(spotifyId) ? null : spotifyId,
                ImagemUrl = imageUrl,
                CriadoEm = DateTime.Now
            };

            await _context.Artistas.AddAsync(artista);
            await _context.SaveChangesAsync();
            return artista;
        }
    }
}
