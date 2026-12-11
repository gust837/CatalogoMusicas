/* =====================================================================
   Atualização incremental (não destrutiva):
   Adiciona persistência em banco para YoutubeVideoId, letra original,
   LRC sincronizado e tradução em português na tabela musicas.
   Evita repetir chamadas à YouTube Data API v3, LRCLIB e Gemini.
   ===================================================================== */

USE CatalogoMusicas;
GO

IF COL_LENGTH('dbo.musicas', 'youtube_video_id') IS NULL
BEGIN
    ALTER TABLE dbo.musicas
        ADD youtube_video_id VARCHAR(20) NULL;
END
GO

IF COL_LENGTH('dbo.musicas', 'letra_original') IS NULL
BEGIN
    ALTER TABLE dbo.musicas
        ADD letra_original NVARCHAR(MAX) NULL;
END
GO

IF COL_LENGTH('dbo.musicas', 'lrc_sincronizado') IS NULL
BEGIN
    ALTER TABLE dbo.musicas
        ADD lrc_sincronizado NVARCHAR(MAX) NULL;
END
GO

IF COL_LENGTH('dbo.musicas', 'traducao_portugues') IS NULL
BEGIN
    ALTER TABLE dbo.musicas
        ADD traducao_portugues NVARCHAR(MAX) NULL;
END
GO
