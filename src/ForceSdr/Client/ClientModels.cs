using ForceSdr.Collections;
using ForceSdr.Resolve;

namespace ForceSdr.Client;

public enum RequestStatus
{
    Pending,
    InProgress,
    Succeeded,
    SucceededPartial,
    Failed,
    Canceling,
    Canceled,
    Finalizing,
    FinalizingFailed
}

public enum ComponentStatus
{
    Created,
    Changed,
    Unchanged,
    Deleted,
    Failed
}

public enum TestLevel
{
    NoTestRun,
    RunSpecifiedTests,
    RunLocalTests,
    RunAllTestsInOrg,
    RunRelevantTests
}

public sealed record ListMetadataQuery(string Type, string? Folder = null);

public sealed record FileProperties(
    string CreatedById,
    string CreatedByName,
    string CreatedDate,
    string FileName,
    string FullName,
    string Id,
    string LastModifiedById,
    string LastModifiedByName,
    string LastModifiedDate,
    string? ManageableState,
    string? NamespacePrefix,
    string Type);

public sealed record AsyncResult(
    string Id,
    bool Done,
    string State,
    string? Message = null,
    string? StatusCode = null);

public sealed record CancelDeployResult(string Id, bool Done);

public sealed record DeployOptions
{
    public bool? AllowMissingFiles { get; init; }

    public bool? AutoUpdatePackage { get; init; }

    public bool? CheckOnly { get; init; }

    public bool? IgnoreWarnings { get; init; }

    public bool? PerformRetrieve { get; init; }

    public bool? PurgeOnDelete { get; init; }

    public bool? RollbackOnError { get; init; }

    public IReadOnlyList<string>? RunTests { get; init; }

    public bool? SinglePackage { get; init; }

    public TestLevel? TestLevel { get; init; }

    public bool UseRest { get; init; }
}

public sealed record DeployMessage(
    bool Changed,
    int? ColumnNumber,
    string? ComponentType,
    bool Created,
    string CreatedDate,
    bool Deleted,
    string FileName,
    string FullName,
    string? Id,
    int? LineNumber,
    string? Problem,
    string? ProblemType,
    bool Success);

public sealed record CodeLocation(
    int Column,
    int Line,
    int NumExecutions,
    double Time);

public sealed record CodeCoverageResult(
    string Id,
    IReadOnlyList<CodeLocation> LocationsNotCovered,
    string Name,
    string? Namespace,
    int NumLocations,
    int NumLocationsNotCovered,
    string Type);

public sealed record CodeCoverageWarning(
    string Id,
    string Message,
    string? Name,
    string? Namespace);

public sealed record RunTestFailure(
    string Id,
    string Message,
    string? MethodName,
    string Name,
    string? Namespace,
    string PackageName,
    bool? SeeAllData,
    string? StackTrace,
    double Time,
    string Type);

public sealed record RunTestSuccess(
    string Id,
    string MethodName,
    string Name,
    string? Namespace,
    bool? SeeAllData,
    double Time);

public sealed record FlowCoverageResult(
    IReadOnlyList<string> ElementsNotCovered,
    string FlowId,
    string FlowName,
    string? FlowNamespace,
    int NumElements,
    int NumElementsNotCovered,
    string ProcessType);

public sealed record FlowCoverageWarning(
    string? FlowId,
    string? FlowName,
    string? FlowNamespace,
    string Message);

public sealed record RunTestResult(
    string? ApexLogId,
    IReadOnlyList<CodeCoverageResult> CodeCoverage,
    IReadOnlyList<CodeCoverageWarning> CodeCoverageWarnings,
    IReadOnlyList<RunTestFailure> Failures,
    IReadOnlyList<FlowCoverageResult> FlowCoverage,
    IReadOnlyList<FlowCoverageWarning> FlowCoverageWarnings,
    int NumFailures,
    int NumTestsRun,
    IReadOnlyList<RunTestSuccess> Successes,
    double TotalTime);

public sealed record DeployNotification(string MessageCode, string MessageText);

public sealed record DeployExtensionResult(string Type, string Status, string? Message = null);

public sealed record DeployDetails(
    IReadOnlyList<DeployMessage> ComponentFailures,
    IReadOnlyList<DeployMessage> ComponentSuccesses,
    RunTestResult? RunTestResult);

public sealed record DeployStatus(
    string Id,
    RequestStatus Status,
    bool Success,
    bool Done,
    bool CheckOnly,
    string CreatedBy,
    string CreatedByName,
    string CreatedDate,
    string? CompletedDate,
    string? LastModifiedDate,
    string? StartDate,
    string? StateDetail,
    string? CanceledBy,
    string? CanceledByName,
    string? ErrorMessage,
    string? ErrorStatusCode,
    bool IgnoreWarnings,
    bool RollbackOnError,
    bool RunTestsEnabled,
    int NumberComponentErrors,
    int NumberComponentsDeployed,
    int NumberComponentsTotal,
    int NumberTestErrors,
    int NumberTestsCompleted,
    int NumberTestsTotal,
    DeployDetails? Details,
    IReadOnlyList<DeployNotification> Notifications,
    IReadOnlyList<DeployExtensionResult> DeployExtensionResults);

public sealed record FileResponse(
    string FullName,
    string Type,
    ComponentStatus State,
    string? FilePath = null,
    string? Error = null,
    string? ProblemType = null,
    int? LineNumber = null,
    int? ColumnNumber = null);

public sealed record ComponentDiagnostic(
    string Error,
    string ProblemType,
    string? FilePath = null,
    int? LineNumber = null,
    int? ColumnNumber = null);

public sealed record DeployOperationResult(
    DeployStatus Status,
    ComponentSet? Components,
    int ZipSize,
    int? ZipFileCount)
{
    public IReadOnlyList<FileResponse> GetFileResponses(string? projectDirectory = null) =>
        FileResponseBuilder.BuildDeployFileResponses(Status, Components, projectDirectory);

    public IReadOnlyList<ComponentDiagnostic> GetDiagnostics()
    {
        IReadOnlyList<DeployMessage>? failures = Status.Details?.ComponentFailures;
        if (failures is null || failures.Count == 0)
        {
            return [];
        }

        List<SourceComponent>? sourceComponents = Components?.GetSourceComponents().ToList();
        var diagnostics = new List<ComponentDiagnostic>(failures.Count);

        foreach (DeployMessage failure in failures)
        {
            SourceComponent? matched = sourceComponents is null
                ? null
                : sourceComponents.FirstOrDefault(c =>
                    string.Equals(c.FullName, failure.FullName, StringComparison.Ordinal)
                    && (string.IsNullOrEmpty(failure.ComponentType)
                        || string.Equals(c.Type.Name, failure.ComponentType, StringComparison.Ordinal)));

            if (matched is not null)
            {
                diagnostics.Add(DeployDiagnosticParser.Parse(matched, failure));
            }
            else
            {
                diagnostics.Add(DeployDiagnosticParser.Parse(component: null, failure));
            }
        }

        return diagnostics;
    }
}

public sealed record RetrieveRequestOptions
{
    public string? ApiVersion { get; init; }

    public IReadOnlyList<string>? PackageNames { get; init; }

    public IReadOnlyList<string>? RootTypesWithDependencies { get; init; }

    public bool SinglePackage { get; init; } = true;

    public IReadOnlyList<string>? SpecificFiles { get; init; }

    public PackageManifest? Unpackaged { get; init; }
}

public sealed record RetrieveMessage(string FileName, string Problem);

public sealed record RetrieveStatus(
    string Id,
    RequestStatus Status,
    bool Success,
    bool Done,
    string? ErrorMessage,
    string? ErrorStatusCode,
    IReadOnlyList<FileProperties> FileProperties,
    IReadOnlyList<RetrieveMessage> Messages,
    string? ZipBase64);

public sealed record RetrieveOperationResult(
    RetrieveStatus Status,
    byte[]? ZipBytes,
    string? OutputDirectory = null,
    IReadOnlyList<string>? WrittenFiles = null,
    ComponentSet? RetrievedComponents = null,
    ComponentSet? LocalComponents = null)
{
    public IReadOnlyList<FileResponse> GetFileResponses() =>
        FileResponseBuilder.BuildRetrieveFileResponses(Status, RetrievedComponents, LocalComponents);
}

public sealed record PollingOptions
{
    public static PollingOptions Default { get; } = new();

    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(1);

    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(33);

    public int MaxRetryableErrors { get; init; } = 3;
}
