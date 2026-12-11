namespace CatalogoMusicas.Interfaces
{
    public interface IStorageService
    {
        Task<string> UploadFotoPerfilAsync(int usuarioId, IFormFile arquivo, string extensao);
        Task RemoverFotoPerfilAsync(string? fotoUrlAtual);
    }
}
