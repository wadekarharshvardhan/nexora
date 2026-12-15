-- 001_InitialSchema.sql
-- Creates the core local-first SQLite tables for Nexora.

CREATE TABLE IF NOT EXISTS Documents (
    Id TEXT PRIMARY KEY,
    Title TEXT NOT NULL,
    FileName TEXT NOT NULL,
    DocumentType TEXT NOT NULL,
    ContentText TEXT NOT NULL,
    Sha256Hash TEXT NOT NULL,
    CreatedAtUtc TEXT NOT NULL,
    UpdatedAtUtc TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS Chunks (
    Id TEXT PRIMARY KEY,
    DocumentId TEXT NOT NULL,
    ChunkIndex INTEGER NOT NULL,
    Content TEXT NOT NULL,
    TokenCount INTEGER NOT NULL DEFAULT 0,
    CreatedAtUtc TEXT NOT NULL,
    FOREIGN KEY (DocumentId) REFERENCES Documents(Id) ON DELETE CASCADE
);

CREATE INDEX IF NOT EXISTS IX_Chunks_DocumentId_ChunkIndex
    ON Chunks (DocumentId, ChunkIndex);

CREATE TABLE IF NOT EXISTS Embeddings (
    Id TEXT PRIMARY KEY,
    ChunkId TEXT NOT NULL,
    ModelName TEXT NOT NULL,
    Dimensions INTEGER NOT NULL,
    VectorBlob BLOB NOT NULL,
    CreatedAtUtc TEXT NOT NULL,
    FOREIGN KEY (ChunkId) REFERENCES Chunks(Id) ON DELETE CASCADE
);

CREATE UNIQUE INDEX IF NOT EXISTS UX_Embeddings_ChunkId_ModelName
    ON Embeddings (ChunkId, ModelName);

CREATE TABLE IF NOT EXISTS Sessions (
    Id TEXT PRIMARY KEY,
    Title TEXT NOT NULL,
    Mode TEXT NOT NULL,
    ConsentAcknowledged INTEGER NOT NULL DEFAULT 0,
    StartedAtUtc TEXT NOT NULL,
    EndedAtUtc TEXT NULL,
    Notes TEXT NULL
);

CREATE TABLE IF NOT EXISTS TranscriptSegments (
    Id TEXT PRIMARY KEY,
    SessionId TEXT NOT NULL,
    AudioSource TEXT NOT NULL,
    SpeakerLabel TEXT NOT NULL,
    Text TEXT NOT NULL,
    StartOffsetMs INTEGER NOT NULL,
    EndOffsetMs INTEGER NOT NULL,
    CreatedAtUtc TEXT NOT NULL,
    FOREIGN KEY (SessionId) REFERENCES Sessions(Id) ON DELETE CASCADE
);

CREATE INDEX IF NOT EXISTS IX_TranscriptSegments_SessionId_StartOffsetMs
    ON TranscriptSegments (SessionId, StartOffsetMs);

CREATE TABLE IF NOT EXISTS Questions (
    Id TEXT PRIMARY KEY,
    SessionId TEXT NOT NULL,
    PromptText TEXT NOT NULL,
    SourceSegmentId TEXT NULL,
    AskedAtUtc TEXT NOT NULL,
    FOREIGN KEY (SessionId) REFERENCES Sessions(Id) ON DELETE CASCADE,
    FOREIGN KEY (SourceSegmentId) REFERENCES TranscriptSegments(Id) ON DELETE SET NULL
);

CREATE INDEX IF NOT EXISTS IX_Questions_SessionId_AskedAtUtc
    ON Questions (SessionId, AskedAtUtc);

CREATE TABLE IF NOT EXISTS Answers (
    Id TEXT PRIMARY KEY,
    QuestionId TEXT NOT NULL,
    ResponseText TEXT NOT NULL,
    ModelName TEXT NOT NULL,
    CitedChunkIdsJson TEXT NOT NULL DEFAULT '[]',
    HasMissingInformation INTEGER NOT NULL DEFAULT 0,
    CreatedAtUtc TEXT NOT NULL,
    FOREIGN KEY (QuestionId) REFERENCES Questions(Id) ON DELETE CASCADE
);

CREATE INDEX IF NOT EXISTS IX_Answers_QuestionId_CreatedAtUtc
    ON Answers (QuestionId, CreatedAtUtc);

CREATE TABLE IF NOT EXISTS Settings (
    Key TEXT PRIMARY KEY,
    Value TEXT NOT NULL,
    UpdatedAtUtc TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS Cache (
    CacheKey TEXT PRIMARY KEY,
    PayloadJson TEXT NOT NULL,
    CreatedAtUtc TEXT NOT NULL,
    ExpiresAtUtc TEXT NULL
);

CREATE INDEX IF NOT EXISTS IX_Cache_ExpiresAtUtc
    ON Cache (ExpiresAtUtc);
