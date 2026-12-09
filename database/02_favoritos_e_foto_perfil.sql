/* =====================================================================
   Atualização incremental (não destrutiva):
   Adiciona suporte a foto de perfil/avatares e músicas favoritas.
   Pode ser executado em qualquer máquina sem apagar dados existentes.
   ===================================================================== */

USE CatalogoMusicas;
GO

IF COL_LENGTH('dbo.usuarios', 'foto_url') IS NULL
BEGIN
    ALTER TABLE dbo.usuarios
        ADD foto_url NVARCHAR(500) NULL;
END
GO

IF OBJECT_ID('dbo.usuario_favoritos', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.usuario_favoritos (
        usuario_id INT          NOT NULL CONSTRAINT FK_uf_usuarios REFERENCES dbo.usuarios(id) ON DELETE CASCADE,
        musica_id  INT          NOT NULL CONSTRAINT FK_uf_musicas  REFERENCES dbo.musicas(id)  ON DELETE CASCADE,
        criado_em  DATETIME2(0) NOT NULL CONSTRAINT DF_uf_criado   DEFAULT SYSDATETIME(),
        CONSTRAINT PK_usuario_favoritos PRIMARY KEY (usuario_id, musica_id)
    );
END
GO
