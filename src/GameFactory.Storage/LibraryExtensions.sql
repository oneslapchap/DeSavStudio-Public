-- Applied to verified v1 libraries after the EF Core base tables and indexes exist.
CREATE TABLE IF NOT EXISTS GameVisibility (
    GameId TEXT NOT NULL PRIMARY KEY,
    Deleted INTEGER NOT NULL CHECK (Deleted IN (0,1))
);

CREATE TABLE IF NOT EXISTS PreferredVersions (
    GameId TEXT NOT NULL PRIMARY KEY,
    VersionId TEXT REFERENCES Versions(Id)
);

CREATE TABLE IF NOT EXISTS BugReports (
    Id TEXT NOT NULL PRIMARY KEY,
    SourceVersionId TEXT NOT NULL REFERENCES Versions(Id),
    Actual TEXT NOT NULL CHECK(length(Actual) BETWEEN 1 AND 400),
    Expected TEXT NOT NULL CHECK(length(Expected) BETWEEN 1 AND 400),
    Steps TEXT NOT NULL CHECK(length(Steps) <= 400),
    Created INTEGER NOT NULL,
    ReplayId TEXT CHECK (ReplayId IS NULL OR (length(ReplayId)=32 AND ReplayId NOT GLOB '*[^0-9a-f]*')),
    CandidateVersionId TEXT UNIQUE REFERENCES Versions(Id),
    Status TEXT NOT NULL DEFAULT 'Open' CHECK(Status IN ('Open','Retest','Fixed','Still happening')),
    CHECK((Status='Open') = (CandidateVersionId IS NULL))
);

CREATE TABLE IF NOT EXISTS BugFixAttempts (
    ReportId TEXT NOT NULL REFERENCES BugReports(Id),
    CandidateVersionId TEXT NOT NULL PRIMARY KEY REFERENCES Versions(Id),
    PreviousCandidateId TEXT REFERENCES Versions(Id)
);
