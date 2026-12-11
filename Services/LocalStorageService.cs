using CatalogoMusicas.Interfaces;

namespace CatalogoMusicas.Services
{
    /// <summary>
    /// Armazenamento local em wwwroot/uploads/perfis para desenvolvimento.
    /// Em produção (containers/cloud), substitua esta implementação por Cloudinary, Cloudflare R2 ou Azure Blob.
    /// </summary>
    public class LocalStorageService : IStorageService
    {
        private readonly IWebHostEnvironment _env;

        public LocalStorageService(IWebHostEnvironment env)
        {
            _env = env;
        }

        private string ObterWebRootPath()
        {
            return string.IsNullOrWhiteSpace(_env.WebRootPath)
                ? Path.Combine(_env.ContentRootPath, "wwwroot")
                : _env.WebRootPath;
        }

        public async Task<string> UploadFotoPerfilAsync(int usuarioId, IFormFile arquivo, string extensao)
        {
            var pastaUploads = Path.Combine(ObterWebRootPath(), "uploads", "perfis");
            Directory.CreateDirectory(pastaUploads);

            var nomeArquivo = $"usuario_{usuarioId}_{Guid.NewGuid():N}{extensao.ToLowerInvariant()}";
            var caminhoDestino = Path.Combine(pastaUploads, nomeArquivo);

            await using var stream = new FileStream(caminhoDestino, FileMode.Create);
            await arquivo.CopyToAsync(stream);

            return $"/uploads/perfis/{nomeArquivo}";
        }

        public Task RemoverFotoPerfilAsync(string? fotoUrlAtual)
        {
            if (string.IsNullOrWhiteSpace(fotoUrlAtual) ||
                !fotoUrlAtual.StartsWith("/uploads/perfis/", StringComparison.OrdinalIgnoreCase))
            {
                return Task.CompletedTask;
            }

            var nomeArquivo = Path.GetFileName(fotoUrlAtual);
            if (string.IsNullOrWhiteSpace(nomeArquivo))
                return Task.CompletedTask;

            var caminhoFisico = Path.Combine(ObterWebRootPath(), "uploads", "perfis", nomeArquivo);
            if (File.Exists(caminhoFisico))
            {
                try { File.Delete(caminhoFisico); } catch { /* ignora erro de IO */ }
            }

            return Task.CompletedTask;
        }
    }
}
