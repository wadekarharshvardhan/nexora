-- 002_AddChunkMetadataAndFts5.sql
-- Adds section/project/date/source metadata to Chunks and creates FTS5 full-text search index.

ALTER TABLE Chunks ADD COLUMN Section TEXT NOT NULL DEFAULT '';
ALTER TABLE Chunks ADD COLUMN ProjectName TEXT NULL;
ALTER TABLE Chunks ADD COLUMN DateRange TEXT NULL;
ALTER TABLE Chunks ADD COLUMN SourceLabel TEXT NOT NULL DEFAULT '';

CREATE VIRTUAL TABLE IF NOT EXISTS ChunksFts USING fts5(
    ChunkId UNINDEXED,
    Section,
    ProjectName,
    SourceLabel,
    Content
);

CREATE TRIGGER IF NOT EXISTS TR_Chunks_AfterInsert
AFTER INSERT ON Chunks
BEGIN
    INSERT INTO ChunksFts (ChunkId, Section, ProjectName, SourceLabel, Content)
    VALUES (new.Id, new.Section, COALESCE(new.ProjectName, ''), new.SourceLabel, new.Content);
END;

CREATE TRIGGER IF NOT EXISTS TR_Chunks_AfterUpdate
AFTER UPDATE ON Chunks
BEGIN
    DELETE FROM ChunksFts WHERE ChunkId = old.Id;
    INSERT INTO ChunksFts (ChunkId, Section, ProjectName, SourceLabel, Content)
    VALUES (new.Id, new.Section, COALESCE(new.ProjectName, ''), new.SourceLabel, new.Content);
END;

CREATE TRIGGER IF NOT EXISTS TR_Chunks_AfterDelete
AFTER DELETE ON Chunks
BEGIN
    DELETE FROM ChunksFts WHERE ChunkId = old.Id;
END;

INSERT INTO ChunksFts (ChunkId, Section, ProjectName, SourceLabel, Content)
SELECT Id, Section, COALESCE(ProjectName, ''), SourceLabel, Content
FROM Chunks;
