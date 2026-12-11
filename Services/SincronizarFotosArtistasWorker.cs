using CatalogoMusicas.BdContextCatalogo;
using Microsoft.EntityFrameworkCore;

namespace CatalogoMusicas.Services
{
    public class SincronizarFotosArtistasWorker : BackgroundService
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<SincronizarFotosArtistasWorker> _logger;

        public SincronizarFotosArtistasWorker(
            IServiceScopeFactory scopeFactory,
            ILogger<SincronizarFotosArtistasWorker> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var context = scope.ServiceProvider.GetRequiredService<CatalogoContext>();

                var artistasSemFoto = await context.Artistas
                    .Where(a => a.SpotifyId != null && (a.ImagemUrl == null || a.ImagemUrl == ""))
                    .ToListAsync(stoppingToken);

                if (artistasSemFoto.Count == 0)
                    return;

                var spotify = scope.ServiceProvider.GetRequiredService<SpotifyService>();
                var imagens = await spotify.ObterImagensArtistasAsync(artistasSemFoto.Select(a => a.SpotifyId!));

                bool houveAlteracao = false;
                foreach (var artista in artistasSemFoto)
                {
                    if (imagens.TryGetValue(artista.SpotifyId!, out var imgUrl) && !string.IsNullOrWhiteSpace(imgUrl))
                    {
                        artista.ImagemUrl = imgUrl;
                        artista.AtualizadoEm = DateTime.Now;
                        houveAlteracao = true;
                    }
                }

                if (houveAlteracao)
                    await context.SaveChangesAsync(stoppingToken);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Não foi possível sincronizar fotos de artistas do Spotify em segundo plano.");
            }
        }
    }
}
