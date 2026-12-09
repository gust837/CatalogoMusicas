using CatalogoMusicas.BdContextCatalogo;
using CatalogoMusicas.Interfaces;
using CatalogoMusicas.Models;
using Microsoft.EntityFrameworkCore;

namespace CatalogoMusicas.Repositories
{
    public class FavoritoRepository : IFavoritoRepository
    {
        private readonly CatalogoContext _context;

        public FavoritoRepository(CatalogoContext context)
        {
            _context = context;
        }

        public async Task<List<Musica>> ListarMusicasFavoritas(int usuarioId)
        {
            var favoritos = await _context.UsuarioFavoritos
                .AsNoTracking()
                .Where(uf => uf.UsuarioId == usuarioId && uf.Musica.Ativo)
                .OrderByDescending(uf => uf.CriadoEm)
                .Include(uf => uf.Musica)
                    .ThenInclude(m => m.Album)
                .Include(uf => uf.Musica)
                    .ThenInclude(m => m.Generos)
                .Include(uf => uf.Musica)
                    .ThenInclude(m => m.MusicaArtista)
                        .ThenInclude(ma => ma.Artista)
                .AsSplitQuery()
                .ToListAsync();

            return favoritos.Select(uf => uf.Musica).ToList();
        }

        public async Task<List<int>> ListarIdsFavoritos(int usuarioId)
        {
            return await _context.UsuarioFavoritos
                .AsNoTracking()
                .Where(uf => uf.UsuarioId == usuarioId && uf.Musica.Ativo)
                .OrderByDescending(uf => uf.CriadoEm)
                .Select(uf => uf.MusicaId)
                .ToListAsync();
        }

        public async Task Adicionar(int usuarioId, int musicaId)
        {
            bool jaExiste = await _context.UsuarioFavoritos
                .AnyAsync(uf => uf.UsuarioId == usuarioId && uf.MusicaId == musicaId);

            if (jaExiste)
                return;

            await _context.UsuarioFavoritos.AddAsync(new UsuarioFavorito
            {
                UsuarioId = usuarioId,
                MusicaId = musicaId,
                CriadoEm = DateTime.Now
            });

            await _context.SaveChangesAsync();
        }

        public async Task Remover(int usuarioId, int musicaId)
        {
            var favorito = await _context.UsuarioFavoritos
                .FirstOrDefaultAsync(uf => uf.UsuarioId == usuarioId && uf.MusicaId == musicaId);

            if (favorito == null)
                return;

            _context.UsuarioFavoritos.Remove(favorito);
            await _context.SaveChangesAsync();
        }
    }
}
