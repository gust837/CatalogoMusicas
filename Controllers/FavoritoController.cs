using CatalogoMusicas.DTOs;
using CatalogoMusicas.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;

namespace CatalogoMusicas.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    [Authorize]
    public class FavoritoController : ControllerBase
    {
        private readonly IFavoritoRepository _favoritoRepository;
        private readonly IMusicaRepository _musicaRepository;

        public FavoritoController(IFavoritoRepository favoritoRepository, IMusicaRepository musicaRepository)
        {
            _favoritoRepository = favoritoRepository;
            _musicaRepository = musicaRepository;
        }

        private bool TentarObterUsuarioId(out int usuarioId)
        {
            var claimId = User.FindFirstValue(ClaimTypes.NameIdentifier);
            return int.TryParse(claimId, out usuarioId);
        }

        [HttpGet]
        public async Task<IActionResult> Listar()
        {
            if (!TentarObterUsuarioId(out int usuarioId))
                return Unauthorized();

            var musicas = await _favoritoRepository.ListarMusicasFavoritas(usuarioId);
            return Ok(musicas.Select(MusicaRespostaDTO.Converter));
        }

        [HttpGet("ids")]
        public async Task<IActionResult> ListarIds()
        {
            if (!TentarObterUsuarioId(out int usuarioId))
                return Unauthorized();

            var ids = await _favoritoRepository.ListarIdsFavoritos(usuarioId);
            return Ok(ids);
        }

        [HttpPost("{musicaId:int}")]
        public async Task<IActionResult> Adicionar(int musicaId)
        {
            if (!TentarObterUsuarioId(out int usuarioId))
                return Unauthorized();

            var musica = await _musicaRepository.BuscarPorId(musicaId);
            if (musica == null)
                return NotFound(new { mensagem = "Música não encontrada." });

            await _favoritoRepository.Adicionar(usuarioId, musicaId);
            return NoContent();
        }

        [HttpDelete("{musicaId:int}")]
        public async Task<IActionResult> Remover(int musicaId)
        {
            if (!TentarObterUsuarioId(out int usuarioId))
                return Unauthorized();

            await _favoritoRepository.Remover(usuarioId, musicaId);
            return NoContent();
        }
    }
}
