-- Local, disposable timing history. Never store a prompt, game name or plain identifier.
PRAGMA user_version = 1;

CREATE TABLE CompletedPasses (
    JobHash BLOB NOT NULL PRIMARY KEY CHECK(length(JobHash) = 32),
    ModelHash BLOB NOT NULL CHECK(length(ModelHash) = 32),
    Complexity INTEGER NOT NULL CHECK(Complexity BETWEEN 1 AND 5),
    Dimension TEXT NOT NULL CHECK(Dimension IN ('2d', '3d')),
    Format TEXT NOT NULL CHECK(Format IN ('prototype', 'polish', 'bugfix', 'campaign', 'puzzle', 'endless', 'variant')),
    ElapsedTicks INTEGER NOT NULL CHECK(ElapsedTicks > 0),
    DesignTicks INTEGER NOT NULL CHECK(DesignTicks > 0 AND DesignTicks <= ElapsedTicks)
) STRICT;

CREATE INDEX ComparablePasses ON CompletedPasses(ModelHash, Complexity, Dimension, Format);
