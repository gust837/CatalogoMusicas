using System;

namespace CatalogoMusicas.Models;

public partial class UsuarioFavorito
{
    public int UsuarioId { get; set; }

    public int MusicaId { get; set; }

    public DateTime CriadoEm { get; set; }

    public virtual Usuario Usuario { get; set; } = null!;

    public virtual Musica Musica { get; set; } = null!;
}
