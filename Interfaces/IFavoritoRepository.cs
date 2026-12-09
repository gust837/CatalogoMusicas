using CatalogoMusicas.Models;

namespace CatalogoMusicas.Interfaces
{
    public interface IFavoritoRepository
    {
        Task<List<Musica>> ListarMusicasFavoritas(int usuarioId);

        Task<List<int>> ListarIdsFavoritos(int usuarioId);

        Task Adicionar(int usuarioId, int musicaId);

        Task Remover(int usuarioId, int musicaId);
    }
}
