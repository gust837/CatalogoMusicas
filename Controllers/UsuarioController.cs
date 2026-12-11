using CatalogoMusicas.BdContextCatalogo;
using CatalogoMusicas.DTOs;
using CatalogoMusicas.Interfaces;
using CatalogoMusicas.Models;
using CatalogoMusicas.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Globalization;
using System.Security.Claims;

namespace CatalogoMusicas.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    [Authorize]
    public class UsuarioController : ControllerBase
    {
        private static readonly HashSet<string> ExtensoesUploadPermitidas = new(StringComparer.OrdinalIgnoreCase)
        {
            ".jpg", ".jpeg", ".png", ".webp"
        };

        private static readonly HashSet<string> ExtensoesAvatarPermitidas = new(StringComparer.OrdinalIgnoreCase)
        {
            ".jpg", ".jpeg", ".png", ".webp", ".svg"
        };

        private const long TamanhoMaximoFotoBytes = 5 * 1024 * 1024; // 5 MB

        private static readonly (string Categoria, string Nome, string SpotifyId)[] ArtistasAvataresPadrao =
        [
            // Rock
            ("Rock", "Queen", "1dfeR4HaWDbWqFHLkxsg1d"),
            ("Rock", "Pink Floyd", "0k17h0D3J5VfsdmQ1iZtE9"),
            ("Rock", "Nirvana", "6olE6TJLqED3rqDCT0VTPh"),
            ("Rock", "Legião Urbana", "6tw6EpC9RgmSRZiZg0n22t"),
            ("Rock", "Arctic Monkeys", "7Ln80lUS6He07XvHI8qqHH"),
            // Pop
            ("Pop", "The Weeknd", "1Xyo4u8uXC1ZmMpatF05PJ"),
            ("Pop", "Michael Jackson", "3fMbdgg4jU18AjLCKBhRSm"),
            ("Pop", "Bruno Mars", "0du5cEVh5yTK9QJze8zA0C"),
            ("Pop", "Dua Lipa", "6M2wZ9GZgrQXHCFfjv46we"),
            ("Pop", "Daft Punk", "4tZwfgrHOc3mvqYlEYSvVi"),
            // Hip Hop
            ("Hip Hop", "Kendrick Lamar", "2YZyLoL8N0Wb9xBt1NhZWg"),
            ("Hip Hop", "Eminem", "7dGJo4pcD2V6oG8kP0tJRR"),
            ("Hip Hop", "Racionais MC's", "29CQLw9uLWsl8Qkz9holfr"),
            ("Hip Hop", "Emicida", "2d9LRvQJnAXRijqIJDDs2K"),
            ("Hip Hop", "Travis Scott", "0Y5tJX1MQlPlqiwlOH1tJY"),
            // MPB
            ("MPB", "Chico Buarque", "6tOsSffQQIXmK8TqsDckKu"),
            ("MPB", "Elis Regina", "0yFvXd36g5sNKYvz0fbqz8"),
            ("MPB", "Milton Nascimento", "3Bnq7jiU506HcPj5Q43zsJ"),
            ("MPB", "Caetano Veloso", "7HGNYPaaSmyEqLLNjy3a32"),
            ("MPB", "Djavan", "5rrmaoBXZ7Jcs4Qb77j0YA"),
            // Sertanejo
            ("Sertanejo", "Marília Mendonça", "1yR65psqiazQpeM79CcGh8"),
            ("Sertanejo", "Chitãozinho & Xororó", "7gJN8W0589FisSYjs17K54"),
            ("Sertanejo", "Jorge & Mateus", "1elUiq4X7pxej6FRlrEzjM"),
            ("Sertanejo", "Bruno & Marrone", "5JXhkyafynxDmSTDO7keru"),
        ];

        private static readonly HashSet<string> DominiosAvatarPermitidos = new(StringComparer.OrdinalIgnoreCase)
        {
            "i.scdn.co"
        };

        private static List<AvatarCategoriaDTO>? _cacheAvataresArtistas;

        private readonly IUsuarioRepository _usuarioRepository;
        private readonly IWebHostEnvironment _env;
        private readonly SpotifyService _spotifyService;
        private readonly CatalogoContext _context;
        private readonly IStorageService _storageService;

        public UsuarioController(
            IUsuarioRepository usuarioRepository,
            IWebHostEnvironment env,
            SpotifyService spotifyService,
            CatalogoContext context,
            IStorageService storageService)
        {
            _usuarioRepository = usuarioRepository;
            _env = env;
            _spotifyService = spotifyService;
            _context = context;
            _storageService = storageService;
        }

        private bool TentarObterUsuarioId(out int usuarioId)
        {
            var claimId = User.FindFirstValue(ClaimTypes.NameIdentifier);
            return int.TryParse(claimId, out usuarioId);
        }

        private string ObterWebRootPath()
        {
            return string.IsNullOrWhiteSpace(_env.WebRootPath)
                ? Path.Combine(_env.ContentRootPath, "wwwroot")
                : _env.WebRootPath;
        }

        private static bool UrlAvatarConfiavel(string url)
        {
            if (string.IsNullOrWhiteSpace(url) || url.Contains(".."))
                return false;

            if (url.StartsWith("/avatares/", StringComparison.OrdinalIgnoreCase))
                return true;

            if (Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
                uri.Scheme == Uri.UriSchemeHttps &&
                DominiosAvatarPermitidos.Contains(uri.Host))
            {
                return true;
            }

            return false;
        }

        private static async Task<bool> AssinaturaImagemValidaAsync(IFormFile arquivo, string extensao)
        {
            var header = new byte[12];
            await using var stream = arquivo.OpenReadStream();
            int lidos = await stream.ReadAsync(header.AsMemory(0, header.Length));
            if (lidos < 4)
                return false;

            var ext = extensao.ToLowerInvariant();
            return ext switch
            {
                ".jpg" or ".jpeg" => header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF,
                ".png" => lidos >= 8 &&
                          header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47 &&
                          header[4] == 0x0D && header[5] == 0x0A && header[6] == 0x1A && header[7] == 0x0A,
                ".webp" => lidos >= 12 &&
                           header[0] == 0x52 && header[1] == 0x49 && header[2] == 0x46 && header[3] == 0x46 &&
                           header[8] == 0x57 && header[9] == 0x45 && header[10] == 0x42 && header[11] == 0x50,
                _ => false
            };
        }

        [HttpGet]
        [Authorize(Roles = "ADMIN")]
        public async Task<IActionResult> Listar()
        {
            var usuarios = await _usuarioRepository.Listar();
            return Ok(usuarios.Select(UsuarioRespostaDTO.Converter));
        }

        [HttpGet("{id:int}")]
        [Authorize(Roles = "ADMIN")]
        public async Task<IActionResult> BuscarPorId(int id)
        {
            var usuario = await _usuarioRepository.BuscarPorId(id);
            if (usuario == null)
                return NotFound(new { mensagem = "Usuário não encontrado." });

            return Ok(UsuarioRespostaDTO.Converter(usuario));
        }

        [HttpGet("meu-perfil")]
        public async Task<IActionResult> ObterMeuPerfil()
        {
            if (!TentarObterUsuarioId(out int usuarioLogadoId))
                return Unauthorized();

            var usuario = await _usuarioRepository.BuscarPorId(usuarioLogadoId);
            if (usuario == null || !usuario.Ativo)
                return NotFound(new { mensagem = "Usuário não encontrado." });

            return Ok(UsuarioRespostaDTO.Converter(usuario));
        }

        [HttpGet("avatares")]
        public async Task<IActionResult> ListarAvatares()
        {
            var categorias = new List<AvatarCategoriaDTO>();

            // 1. Artistas do catálogo que já possuem foto real no banco
            var artistasCatalogo = await _context.Artistas
                .AsNoTracking()
                .Where(a => a.ImagemUrl != null && a.ImagemUrl != "")
                .OrderBy(a => a.Nome)
                .Select(a => new AvatarItemDTO(a.Nome, "Artistas do Acervo", a.ImagemUrl!))
                .ToListAsync();

            if (artistasCatalogo.Count > 0)
            {
                categorias.Add(new AvatarCategoriaDTO("Artistas do Acervo", artistasCatalogo));
            }

            // 2. Galeria pré-pronta de artistas por gênero (modelo Netflix / Prime Video) via Spotify com cache
            if (_cacheAvataresArtistas == null)
            {
                var imagens = await _spotifyService.ObterImagensArtistasAsync(
                    ArtistasAvataresPadrao.Select(a => a.SpotifyId));

                if (imagens.Count > 0)
                {
                    var grupos = ArtistasAvataresPadrao
                        .GroupBy(a => a.Categoria)
                        .Select(g => new AvatarCategoriaDTO(
                            g.Key,
                            g.Where(item => imagens.TryGetValue(item.SpotifyId, out var u) && !string.IsNullOrWhiteSpace(u))
                             .Select(item => new AvatarItemDTO(item.Nome, g.Key, imagens[item.SpotifyId]!))
                             .ToList()))
                        .Where(c => c.Avatares.Count > 0)
                        .ToList();

                    if (grupos.Count > 0)
                        _cacheAvataresArtistas = grupos;
                }
            }

            if (_cacheAvataresArtistas != null)
            {
                categorias.AddRange(_cacheAvataresArtistas);
            }

            // 3. Avatares locais em wwwroot/avatares
            var pastaAvatares = Path.Combine(ObterWebRootPath(), "avatares");
            if (Directory.Exists(pastaAvatares))
            {
                var subpastas = Directory.GetDirectories(pastaAvatares)
                    .OrderBy(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase);

                foreach (var subpasta in subpastas)
                {
                    var nomePasta = Path.GetFileName(subpasta);
                    var nomeCategoria = FormatarNomeExibicao(nomePasta);

                    var itens = Directory.GetFiles(subpasta)
                        .Where(arq => ExtensoesAvatarPermitidas.Contains(Path.GetExtension(arq)))
                        .OrderBy(arq => Path.GetFileName(arq), StringComparer.OrdinalIgnoreCase)
                        .Select(arq =>
                        {
                            var arquivo = Path.GetFileName(arq);
                            var nomeAvatar = FormatarNomeExibicao(Path.GetFileNameWithoutExtension(arq));
                            var url = $"/avatares/{Uri.EscapeDataString(nomePasta)}/{Uri.EscapeDataString(arquivo)}";
                            return new AvatarItemDTO(nomeAvatar, nomeCategoria, url);
                        })
                        .ToList();

                    if (itens.Count > 0)
                        categorias.Add(new AvatarCategoriaDTO(nomeCategoria, itens));
                }

                var soltos = Directory.GetFiles(pastaAvatares)
                    .Where(arq => ExtensoesAvatarPermitidas.Contains(Path.GetExtension(arq)))
                    .OrderBy(arq => Path.GetFileName(arq), StringComparer.OrdinalIgnoreCase)
                    .Select(arq =>
                    {
                        var arquivo = Path.GetFileName(arq);
                        var nomeAvatar = FormatarNomeExibicao(Path.GetFileNameWithoutExtension(arq));
                        var url = $"/avatares/{Uri.EscapeDataString(arquivo)}";
                        return new AvatarItemDTO(nomeAvatar, "Galeria", url);
                    })
                    .ToList();

                if (soltos.Count > 0)
                    categorias.Add(new AvatarCategoriaDTO("Galeria", soltos));
            }

            return Ok(categorias);
        }

        [HttpPut("meu-perfil/avatar")]
        public async Task<IActionResult> SelecionarAvatar([FromBody] SelecionarAvatarDTO dto)
        {
            if (!TentarObterUsuarioId(out int usuarioLogadoId))
                return Unauthorized();

            var url = dto.FotoUrl.Trim();
            if (!UrlAvatarConfiavel(url))
                return BadRequest(new { mensagem = "URL de avatar inválida ou de domínio não permitido." });

            var usuarioExistente = await _usuarioRepository.BuscarPorId(usuarioLogadoId);
            if (usuarioExistente == null)
                return NotFound(new { mensagem = "Usuário não encontrado." });

            await _storageService.RemoverFotoPerfilAsync(usuarioExistente.FotoUrl);
            await _usuarioRepository.AtualizarFoto(usuarioLogadoId, url);

            return Ok(new { fotoUrl = url });
        }

        [HttpPost("meu-perfil/foto")]
        [Consumes("multipart/form-data")]
        [RequestSizeLimit(TamanhoMaximoFotoBytes)]
        public async Task<IActionResult> UploadFotoPerfil([FromForm] UploadFotoDTO dto)
        {
            if (!TentarObterUsuarioId(out int usuarioLogadoId))
                return Unauthorized();

            var arquivo = dto.Arquivo;
            if (arquivo == null || arquivo.Length == 0)
                return BadRequest(new { mensagem = "Envie um arquivo de imagem válido." });

            if (arquivo.Length > TamanhoMaximoFotoBytes)
                return BadRequest(new { mensagem = "A imagem deve ter no máximo 5 MB." });

            var extensao = Path.GetExtension(arquivo.FileName);
            if (string.IsNullOrWhiteSpace(extensao) || !ExtensoesUploadPermitidas.Contains(extensao))
                return BadRequest(new { mensagem = "Formato não suportado. Use JPG, PNG ou WEBP." });

            if (!await AssinaturaImagemValidaAsync(arquivo, extensao))
                return BadRequest(new { mensagem = "O conteúdo do arquivo não corresponde a uma imagem JPG, PNG ou WEBP válida." });

            var usuarioExistente = await _usuarioRepository.BuscarPorId(usuarioLogadoId);
            if (usuarioExistente == null)
                return NotFound(new { mensagem = "Usuário não encontrado." });

            var novaUrl = await _storageService.UploadFotoPerfilAsync(usuarioLogadoId, arquivo, extensao);
            await _storageService.RemoverFotoPerfilAsync(usuarioExistente.FotoUrl);

            await _usuarioRepository.AtualizarFoto(usuarioLogadoId, novaUrl);

            return Ok(new { fotoUrl = novaUrl });
        }

        [HttpDelete("meu-perfil/foto")]
        public async Task<IActionResult> RemoverFotoPerfil()
        {
            if (!TentarObterUsuarioId(out int usuarioLogadoId))
                return Unauthorized();

            var usuarioExistente = await _usuarioRepository.BuscarPorId(usuarioLogadoId);
            if (usuarioExistente == null)
                return NotFound(new { mensagem = "Usuário não encontrado." });

            await _storageService.RemoverFotoPerfilAsync(usuarioExistente.FotoUrl);
            await _usuarioRepository.AtualizarFoto(usuarioLogadoId, null);

            return NoContent();
        }

        [HttpPost]
        [Authorize(Roles = "ADMIN")]
        public async Task<IActionResult> Cadastrar([FromBody] UsuarioDTO dto)
        {
            if (string.IsNullOrWhiteSpace(dto.Senha))
                return BadRequest(new { mensagem = "A senha é obrigatória para cadastrar um novo usuário." });

            if (!string.Equals(dto.Perfil, "USER", StringComparison.OrdinalIgnoreCase))
                return BadRequest(new { mensagem = "Não é permitido cadastrar novos usuários com perfil ADMIN." });

            var emailNormalizado = dto.Email.Trim();
            var emailExistente = await _usuarioRepository.BuscarPorEmail(emailNormalizado);
            if (emailExistente != null)
                return Conflict(new { mensagem = "Este email já está cadastrado." });

            var novoUsuario = new Usuario
            {
                Nome = dto.Nome.Trim(),
                Email = emailNormalizado,
                SenhaHash = dto.Senha,
                Perfil = "USER",
                Ativo = dto.Ativo,
                CriadoEm = DateTime.Now
            };

            await _usuarioRepository.Cadastrar(novoUsuario);
            return CreatedAtAction(nameof(BuscarPorId), new { id = novoUsuario.Id }, UsuarioRespostaDTO.Converter(novoUsuario));
        }

        [HttpPut("{id:int}")]
        [Authorize(Roles = "ADMIN")]
        public async Task<IActionResult> Atualizar(int id, [FromBody] UsuarioDTO dto)
        {
            if (TentarObterUsuarioId(out int usuarioLogadoId) && id == usuarioLogadoId && !dto.Ativo)
                return BadRequest(new { mensagem = "Você não pode desativar sua própria conta." });

            var usuarioExistente = await _usuarioRepository.BuscarPorId(id);
            if (usuarioExistente == null)
                return NotFound(new { mensagem = "Usuário não encontrado." });

            if (!string.Equals(usuarioExistente.Perfil, "ADMIN", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(dto.Perfil, "ADMIN", StringComparison.OrdinalIgnoreCase))
            {
                return BadRequest(new { mensagem = "Não é permitido alterar o perfil de um usuário para ADMIN." });
            }

            var emailNormalizado = dto.Email.Trim();
            var usuarioMesmoEmail = await _usuarioRepository.BuscarPorEmail(emailNormalizado);
            if (usuarioMesmoEmail != null && usuarioMesmoEmail.Id != id)
                return Conflict(new { mensagem = "Este email já está em uso." });

            var dadosAtualizado = new Usuario
            {
                Nome = dto.Nome.Trim(),
                Email = emailNormalizado,
                SenhaHash = dto.Senha ?? string.Empty,
                Perfil = usuarioExistente.Perfil,
                Ativo = dto.Ativo
            };

            await _usuarioRepository.Atualizar(id, dadosAtualizado);
            return NoContent();
        }

        [HttpPut("meu-perfil")]
        public async Task<IActionResult> AtualizarMeuPerfil([FromBody] UsuarioAutenticacaoDTO dto)
        {
            if (!TentarObterUsuarioId(out int usuarioLogadoId))
                return Unauthorized();

            var usuarioExistente = await _usuarioRepository.BuscarPorId(usuarioLogadoId);
            if (usuarioExistente == null)
                return NotFound(new { mensagem = "Usuário não encontrado." });

            var emailNormalizado = dto.Email.Trim();
            var usuarioMesmoEmail = await _usuarioRepository.BuscarPorEmail(emailNormalizado);
            if (usuarioMesmoEmail != null && usuarioMesmoEmail.Id != usuarioLogadoId)
                return Conflict(new { mensagem = "Este email já está em uso." });

            var dadosAtualizados = new Usuario
            {
                Nome = dto.Nome.Trim(),
                Email = emailNormalizado,
                SenhaHash = dto.Senha ?? string.Empty,
                Perfil = usuarioExistente.Perfil,
                Ativo = usuarioExistente.Ativo
            };

            await _usuarioRepository.Atualizar(usuarioLogadoId, dadosAtualizados);
            return NoContent();
        }

        [HttpDelete("{id:int}")]
        [Authorize(Roles = "ADMIN")]
        public async Task<IActionResult> Desativar(int id)
        {
            if (TentarObterUsuarioId(out int usuarioLogadoId) && id == usuarioLogadoId)
                return BadRequest(new { mensagem = "Você não pode desativar sua própria conta." });

            var usuarioExistente = await _usuarioRepository.BuscarPorId(id);
            if (usuarioExistente == null)
                return NotFound(new { mensagem = "Usuário não encontrado." });

            await _usuarioRepository.Deletar(id);
            return NoContent();
        }

        private static string FormatarNomeExibicao(string texto)
        {
            var limpo = texto.Replace('-', ' ').Replace('_', ' ').Trim();
            return string.IsNullOrWhiteSpace(limpo)
                ? texto
                : CultureInfo.GetCultureInfo("pt-BR").TextInfo.ToTitleCase(limpo.ToLower(CultureInfo.GetCultureInfo("pt-BR")));
        }
    }
}
