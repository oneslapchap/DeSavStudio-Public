-- Applied after the Studio library opens. Mappings survive removal from the Library.
CREATE TABLE IF NOT EXISTS GameRepositories (
    GameId TEXT PRIMARY KEY, Marker TEXT NOT NULL UNIQUE, Owner TEXT COLLATE NOCASE,
    Name TEXT COLLATE NOCASE, RepositoryId INTEGER UNIQUE, Url TEXT UNIQUE,
    Branch TEXT NOT NULL DEFAULT 'main' CHECK (Branch = 'main'), LatestCommit TEXT,
    SizeKiB INTEGER, LastPush INTEGER, State TEXT NOT NULL, Error TEXT, Failures INTEGER NOT NULL,
    RetryAt INTEGER, UNIQUE(Owner,Name)
);

CREATE TABLE IF NOT EXISTS GameRepositoryCommits (
    GameId TEXT NOT NULL REFERENCES GameRepositories(GameId),
    VersionId TEXT NOT NULL, CommitSha TEXT NOT NULL,
    PRIMARY KEY(GameId,VersionId), UNIQUE(GameId,CommitSha)
);
