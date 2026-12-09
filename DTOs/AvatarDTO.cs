using System.ComponentModel.DataAnnotations;

namespace CatalogoMusicas.DTOs
{
    public record AvatarItemDTO(string Nome, string Categoria, string Url);

    public record AvatarCategoriaDTO(string Categoria, List<AvatarItemDTO> Avatares);

    public class SelecionarAvatarDTO
    {
        [Required(ErrorMessage = "A URL do avatar é obrigatória.")]
        [StringLength(500)]
        public string FotoUrl { get; set; } = string.Empty;
    }

    public class UploadFotoDTO
    {
        public IFormFile? Arquivo { get; set; }
    }
}
