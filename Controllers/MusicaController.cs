using CatalogoMusicas.DTOs;
using CatalogoMusicas.Interfaces;
using CatalogoMusicas.Models;
using CatalogoMusicas.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace CatalogoMusicas.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    [Authorize]
    public class MusicaController : ControllerBase
    {
        private readonly IMusicaRepository _musicaRepository;
        private readonly IGeneroRepository _generoRepository;
        private readonly SpotifyService _spotifyService;
        private readonly LetraService _letraService;

        public MusicaController(
            IMusicaRepository musicaRepository,
            IGeneroRepository generoRepository,
            SpotifyService spotifyService,
            LetraService letraService)
        {
            _musicaRepository = musicaRepository;
            _generoRepository = generoRepository;
            _spotifyService = spotifyService;
            _letraService = letraService;
        }

        [HttpGet]
        [AllowAnonymous]
        public async Task<IActionResult> Listar(
            [FromQuery] int pagina = 1,
            [FromQuery] int tamanhoPagina = 10,
            [FromQuery] string? busca = null,
            [FromQuery] int? generoId = null,
            [FromQuery] string? artista = null,
            [FromQuery] string? ordenacao = null)
        {
            var (musicas, total) = await _musicaRepository.ListarPaginado(
                pagina,
                tamanhoPagina,
                busca,
                generoId,
                artista,
                ordenacao);

            return Ok(new
            {
                total,
                pagina,
                tamanhoPagina,
                itens = musicas.Select(MusicaRespostaDTO.Converter)
            });
        }

        [HttpGet("{id:int}")]
        [AllowAnonymous]
        public async Task<IActionResult> BuscarPorId(int id)
        {
            var musica = await _musicaRepository.BuscarPorId(id);
            if (musica == null)
                return NotFound(new { mensagem = "Música não encontrada." });

            return Ok(MusicaRespostaDTO.Converter(musica));
        }

        [HttpPost("importar-spotify")]
        [Authorize(Roles = "ADMIN")]
        public async Task<IActionResult> ImportarDoSpotify([FromBody] MusicaImportacaoSpotify dto)
        {
            var generos = await _generoRepository.BuscarPorIds(dto.IdGeneros);
            if (generos.Count == 0)
                return BadRequest(new { mensagem = "Selecione pelo menos um gênero válido." });

            var jaExiste = await _musicaRepository.BuscarPorSpotifyId(dto.SpotifyTrackId);
            if (jaExiste != null)
            {
                if (jaExiste.Ativo)
                    return Conflict(new { mensagem = "Esta música do Spotify já está cadastrada no catálogo." });

                // Música tinha sido excluída logicamente: reativa com a nova descrição e gêneros
                await _musicaRepository.Reativar(jaExiste.Id, dto.Descricao, generos);
                var musicaReativada = await _musicaRepository.BuscarPorId(jaExiste.Id);
                return CreatedAtAction(nameof(BuscarPorId), new { id = jaExiste.Id }, MusicaRespostaDTO.Converter(musicaReativada!));
            }

            var trackSpotify = await _spotifyService.ObterFaixaPorIdAsync(dto.SpotifyTrackId);
            if (trackSpotify == null)
                return NotFound(new { mensagem = "Música não encontrada na API do Spotify." });

            var artistaPrincipal = trackSpotify.Artistas.FirstOrDefault().Nome;
            if (!string.IsNullOrWhiteSpace(artistaPrincipal) &&
                await _musicaRepository.ExistePorTituloEArtistaAsync(trackSpotify.Titulo, artistaPrincipal))
            {
                return Conflict(new { mensagem = $"\"{trackSpotify.Titulo}\" de {artistaPrincipal} já está cadastrada no catálogo (outra versão/lançamento)." });
            }

            var album = await _musicaRepository.ObterOuCriarAlbumAsync(
                trackSpotify.AlbumTitulo,
                trackSpotify.AlbumSpotifyId,
                trackSpotify.AlbumDataLancamento,
                trackSpotify.AlbumDataPrecisao,
                trackSpotify.AlbumCapaUrl);

            var novaMusica = new Musica
            {
                SpotifyId = trackSpotify.SpotifyId,
                Titulo = trackSpotify.Titulo,
                Descricao = dto.Descricao,
                AlbumId = album.Id,
                DuracaoMs = trackSpotify.DuracaoMs,
                Ativo = true,
                CriadoEm = DateTime.Now,
                Generos = generos
            };

            byte ordem = 1;
            foreach (var art in trackSpotify.Artistas)
            {
                var artista = await _musicaRepository.ObterOuCriarArtistaAsync(art.Nome, art.SpotifyId, art.ImagemUrl);
                novaMusica.MusicaArtista.Add(new MusicaArtista
                {
                    ArtistaId = artista.Id,
                    Ordem = ordem++
                });
            }

            await _musicaRepository.Cadastrar(novaMusica);

            var musicaCompleta = await _musicaRepository.BuscarPorId(novaMusica.Id);
            return CreatedAtAction(nameof(BuscarPorId), new { id = novaMusica.Id }, MusicaRespostaDTO.Converter(musicaCompleta!));
        }

        [HttpGet("{id:int}/letra")]
        [AllowAnonymous]
        [EnableRateLimiting("externo")]
        public async Task<IActionResult> ObterLetra(int id)
        {
            var musica = await _musicaRepository.BuscarPorId(id);
            if (musica == null)
                return NotFound(new { mensagem = "Música não encontrada." });
            var artistaPrincipal = musica.MusicaArtista
                .OrderBy(ma => ma.Ordem)
                .Select(ma => ma.Artista.Nome)
                .FirstOrDefault() ?? string.Empty;
            var resultado = await _letraService.ObterLetraAsync(
                musica.Id,
                musica.Titulo,
                artistaPrincipal,
                musica.Album?.Titulo,
                musica.DuracaoMs);
            if (resultado.LetraOriginal == null &&
                resultado.LinhasSincronizadas.Count == 0 &&
                string.IsNullOrWhiteSpace(resultado.YoutubeVideoId))
                return NotFound(new { mensagem = "Letra e áudio não encontrados para esta música." });
            return Ok(resultado);
        }

        [HttpGet("{id:int}/audio-alternativo")]
        [AllowAnonymous]
        [EnableRateLimiting("externo")]
        public async Task<IActionResult> ObterAudioAlternativo(int id, [FromQuery] string? excluir = null)
        {
            var musica = await _musicaRepository.BuscarPorId(id);
            if (musica == null)
                return NotFound(new { mensagem = "Música não encontrada." });

            var artistaPrincipal = musica.MusicaArtista
                .OrderBy(ma => ma.Ordem)
                .Select(ma => ma.Artista.Nome)
                .FirstOrDefault() ?? string.Empty;

            var excluirLista = string.IsNullOrWhiteSpace(excluir)
                ? []
                : excluir.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            var candidatos = await _letraService.ObterYoutubeAlternativosAsync(
                musica.Id,
                musica.Titulo,
                artistaPrincipal,
                musica.DuracaoMs,
                excluirLista);

            return Ok(new { youtubeCandidatos = candidatos });
        }

        [HttpGet("{id:int}/traducao")]
        [AllowAnonymous]
        [EnableRateLimiting("externo")]
        public async Task<IActionResult> ObterTraducao(int id)
        {
            var musica = await _musicaRepository.BuscarPorId(id);
            if (musica == null)
                return NotFound(new { mensagem = "Música não encontrada." });
            var artistaPrincipal = musica.MusicaArtista
                .OrderBy(ma => ma.Ordem)
                .Select(ma => ma.Artista.Nome)
                .FirstOrDefault() ?? string.Empty;
            var traducao = await _letraService.ObterTraducaoAsync(
                musica.Id,
                musica.Titulo,
                artistaPrincipal,
                musica.Album?.Titulo,
                musica.DuracaoMs);
            return Ok(new { traducaoPortugues = traducao });
        }

        [HttpPost]
        [Authorize(Roles = "ADMIN")]
        public async Task<IActionResult> CadastrarManual([FromBody] MusicaDTO dto)
        {
            if (!string.IsNullOrWhiteSpace(dto.SpotifyId))
            {
                var jaExiste = await _musicaRepository.BuscarPorSpotifyId(dto.SpotifyId);
                if (jaExiste != null)
                    return Conflict(new { mensagem = "Já existe uma música com este SpotifyId." });
            }

            var generos = await _generoRepository.BuscarPorIds(dto.IdGeneros);
            if (generos.Count == 0)
                return BadRequest(new { mensagem = "Selecione pelo menos um gênero válido." });

            int? albumId = null;
            if (!string.IsNullOrWhiteSpace(dto.AlbumTitulo))
            {
                var album = await _musicaRepository.ObterOuCriarAlbumAsync(
                    dto.AlbumTitulo,
                    null,
                    dto.AlbumDataLancamento,
                    dto.AlbumDataPrecisao,
                    dto.AlbumCapaUrl);
                albumId = album.Id;
            }

            var novaMusica = new Musica
            {
                SpotifyId = string.IsNullOrWhiteSpace(dto.SpotifyId) ? null : dto.SpotifyId,
                Titulo = dto.Titulo,
                Descricao = dto.Descricao,
                AlbumId = albumId,
                DuracaoMs = dto.Duracao,
                Ativo = true,
                CriadoEm = DateTime.Now,
                Generos = generos
            };

            byte ordem = 1;
            var artistasLimpos = dto.NomeArtistas
                .Select(n => n.Trim())
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Distinct(StringComparer.OrdinalIgnoreCase);

            foreach (var nomeArtista in artistasLimpos)
            {
                var artista = await _musicaRepository.ObterOuCriarArtistaAsync(nomeArtista);
                novaMusica.MusicaArtista.Add(new MusicaArtista
                {
                    ArtistaId = artista.Id,
                    Ordem = ordem++
                });
            }

            await _musicaRepository.Cadastrar(novaMusica);

            var musicaCompleta = await _musicaRepository.BuscarPorId(novaMusica.Id);
            return CreatedAtAction(nameof(BuscarPorId), new { id = novaMusica.Id }, MusicaRespostaDTO.Converter(musicaCompleta!));
        }

        [HttpPut("{id:int}")]
        [Authorize(Roles = "ADMIN")]
        public async Task<IActionResult> Atualizar(int id, [FromBody] MusicaDTO dto)
        {
            var musicaExistente = await _musicaRepository.BuscarPorId(id);
            if (musicaExistente == null)
                return NotFound(new { mensagem = "Música não encontrada." });

            var generos = await _generoRepository.BuscarPorIds(dto.IdGeneros);
            if (generos.Count == 0)
                return BadRequest(new { mensagem = "Selecione pelo menos um gênero válido." });

            int? albumId = musicaExistente.AlbumId;
            if (!string.IsNullOrWhiteSpace(dto.AlbumTitulo))
            {
                var album = await _musicaRepository.ObterOuCriarAlbumAsync(
                    dto.AlbumTitulo,
                    null,
                    dto.AlbumDataLancamento,
                    dto.AlbumDataPrecisao,
                    dto.AlbumCapaUrl);
                albumId = album.Id;
            }

            var dadosAtualizados = new Musica
            {
                Titulo = dto.Titulo,
                Descricao = dto.Descricao,
                DuracaoMs = dto.Duracao,
                SpotifyId = string.IsNullOrWhiteSpace(dto.SpotifyId) ? null : dto.SpotifyId,
                AlbumId = albumId
            };

            await _musicaRepository.Atualizar(id, dadosAtualizados, dto.NomeArtistas, generos);
            return NoContent();
        }

        [HttpDelete("{id:int}")]
        [Authorize(Roles = "ADMIN")]
        public async Task<IActionResult> Excluir(int id)
        {
            var musicaExistente = await _musicaRepository.BuscarPorId(id);
            if (musicaExistente == null)
                return NotFound(new { mensagem = "Música não encontrada." });

            await _musicaRepository.DeletarLogico(id);
            return NoContent();
        }

        [HttpPost("excluir-lote")]
        [Authorize(Roles = "ADMIN")]
        public async Task<IActionResult> ExcluirEmLote([FromBody] ExcluirMusicasLoteDTO dto)
        {
            if (dto.Ids == null || dto.Ids.Count == 0)
                return BadRequest(new { mensagem = "Selecione pelo menos uma música para excluir." });

            var removidas = await _musicaRepository.DeletarLogicoEmLote(dto.Ids);
            return Ok(new { removidas });
        }
    }

    public record ExcluirMusicasLoteDTO(List<int> Ids);
}
