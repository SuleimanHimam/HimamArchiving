using Archiving.Application.Common.Models;
using Archiving.Application.Features.Workflow;

namespace Archiving.Application.Common.Interfaces;

public interface IWorkflowService
{
    // Definitions
    Task<IReadOnlyList<WorkflowDefinitionListItem>> ListDefinitionsAsync(CancellationToken ct = default);
    Task<Result<WorkflowDefinitionDto>> GetDefinitionAsync(long id, CancellationToken ct = default);
    Task<Result<WorkflowDefinitionDto>> CreateDefinitionAsync(CreateWorkflowDefinitionRequest request, CancellationToken ct = default);
    /// <summary>Replaces a route's settings and stages. Refused once any request has run on it.</summary>
    Task<Result<WorkflowDefinitionDto>> UpdateDefinitionAsync(long id, CreateWorkflowDefinitionRequest request, CancellationToken ct = default);
    Task<Result<WorkflowDefinitionDto>> SetDefinitionActiveAsync(long id, bool isActive, CancellationToken ct = default);
    /// <summary>Soft delete. Refused while runs or other modules point at the route.</summary>
    Task<Result<bool>> DeleteDefinitionAsync(long id, CancellationToken ct = default);

    // Instances
    Task<Result<WorkflowInstanceDto>> StartAsync(StartWorkflowRequest request, CancellationToken ct = default);
    /// <summary>Starts a run in somebody else's name, for a module that raises requests by itself. Not part of
    /// <see cref="StartWorkflowRequest"/>, which clients send: nobody names the initiator from outside.
    /// <paramref name="rootInternalMailId"/> is the message the run's own messages thread under.</summary>
    Task<Result<WorkflowInstanceDto>> StartForAsync(StartWorkflowRequest request, long initiatorUserId,
        long? rootInternalMailId = null, CancellationToken ct = default) =>
        throw new NotSupportedException();
    Task<Result<WorkflowInstanceDto>> GetInstanceAsync(long id, CancellationToken ct = default);

    // Worklist (the caller's open tasks) + acting on a task
    Task<IReadOnlyList<WorklistItem>> MyWorklistAsync(CancellationToken ct = default);
    Task<Result<WorkflowInstanceDto>> ActOnTaskAsync(long taskId, WorkflowActionRequest request, CancellationToken ct = default);

    /// <summary>Starts the workflow configured for a newly composed internal mail, if any is. Returns
    /// null when no definition is bound to that mail's category — the ordinary case, and not an error.</summary>
    Task<WorkflowInstanceDto?> StartForInternalMailAsync(long internalMailId, long? mailCategoryId, CancellationToken ct = default);

    /// <summary>Puts a run parked on «إعادة للتعديل» back in motion after the requester has corrected
    /// the request. Only the requester may resubmit, and the instance — with everything already
    /// approved — is preserved.</summary>
    Task<Result<WorkflowInstanceDto>> ResubmitAsync(long instanceId, string? note, CancellationToken ct = default);

    /// <summary>Resubmission of an approval run by its owning module, which has already checked who may
    /// resubmit. Resumes where the returning stage was configured to, keeping earlier approvals.</summary>
    Task<Result<WorkflowInstanceDto>> ResumeForModuleAsync(long instanceId, string? note, CancellationToken ct = default);

    /// <summary>Withdraws a run that is still in flight: its open tasks leave every worklist.</summary>
    Task<Result<bool>> CancelRunAsync(long instanceId, string reason, CancellationToken ct = default);

    /// <summary>The run attached to a piece of internal correspondence, with its timeline. Null when
    /// the correspondence is not part of a workflow.</summary>
    Task<WorkflowMailContextDto?> ContextForInternalMailAsync(long internalMailId, CancellationToken ct = default);

    /// <summary>Workflow columns for one page of the internal-mail list, keyed by mail id. Mails that
    /// are not part of a run are simply absent from the result.</summary>
    Task<IReadOnlyDictionary<long, WorkflowMailBadge>> BadgesForMailsAsync(
        IReadOnlyCollection<long> internalMailIds, CancellationToken ct = default);
}
