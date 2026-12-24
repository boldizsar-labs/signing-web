namespace DirectSigner.Web.Data;

public enum SigningMode
{
    Personal = 0,
    Seal = 1
}

public enum SessionOperation
{
    Sign = 0,
    Extend = 1
}

public enum AsicGrouping
{
    SingleContainer = 0,
    PerFile = 1
}

public enum SessionStatus
{
    Draft = 0,
    InProgress = 1,
    AwaitingApproval = 2,
    DelayedQueued = 3,
    Completed = 4,
    PartiallyCompleted = 5,
    Failed = 6,
    Cancelled = 7
}

public enum SubmissionKind
{
    PadesBatch = 0,
    AsicJob = 1,
    PadesExtend = 2
}

public enum SubmissionStatus
{
    Pending = 0,
    Queued = 1,
    Running = 2,
    AwaitingApproval = 3,
    Done = 4,
    Failed = 5,
    Cancelled = 6
}

public enum DocumentStatus
{
    Draft = 0,
    Pending = 1,
    Queued = 2,
    Running = 3,
    Done = 4,
    Failed = 5,
    Cancelled = 6
}

public static class AppRoles
{
    public const string User = "User";
    public const string Admin = "Admin";
}
