using Archiving.Application.Common.Interfaces;
using Archiving.Application.Common.Models;
using Archiving.Application.Features.Workflow;
using Archiving.Domain.Entities;
using Archiving.Domain.Enums;
using Archiving.Domain.Events;
using Archiving.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Archiving.Infrastructure.Services;

/// <summary>The routing engine: admin-defined definitions run as instances whose open tasks form worklists.
/// Tasks bind to a <b>position</b> (the seat) so work follows occupancy, not the person.</summary>
public sealed class WorkflowService(
    AppDbContext db,
    ICurrentUser currentUser,
    IAuditWriter audit,
    IDelegationService delegations,
    IWorkflowMailRouter mailRouter,
    Archiving.Application.Features.Core.IApprovalOutcomeHandler? approvalOutcomes = null,
    IApproverAbsence? absence = null) : IWorkflowService
{
    private const string EntityType = "Workflow";

    /// <summary>Entity type of a run driven by internal correspondence.</summary>
    public const string InternalMailEntityType = "InternalMail";

    /// <summary>Tasks opened during the current call that still need their step correspondence.
    ///
    /// <para>The mail cannot be written inside <see cref="OpenTaskCoreAsync"/>: a task has no id until
    /// it is saved, and saving there would dispatch the domain events queued by the caller before the
    /// run's own state change is committed. So the ids are collected and flushed once, after the save
    /// that makes the advance real — which also means a failed advance sends nothing.</para></summary>
    private readonly List<WorkflowTask> _pendingTaskObjects = [];

    /// <summary>Writes the step correspondence for every task opened since the last flush. Ids are read
    /// after the save, so each task exists before its message points at it. Failure to generate a
    /// message never fails the advance — the task is still in the worklist, and the notification the
    /// engine already queued still fired.</summary>
    private async Task FlushStepMailsAsync(long instanceId, CancellationToken ct)
    {
        if (_pendingTaskObjects.Count == 0) return;
        var ids = _pendingTaskObjects.Where(t => t.Id != 0).Select(t => t.Id).ToList();
        _pendingTaskObjects.Clear();
        foreach (var taskId in ids)
            await mailRouter.SendStepAsync(instanceId, taskId, ct);
    }

    // ---- Definitions ----

    public async Task<IReadOnlyList<WorkflowDefinitionListItem>> ListDefinitionsAsync(CancellationToken ct = default) =>
        await db.WorkflowDefinitions.Where(d => !d.IsDeleted).OrderBy(d => d.Name)
            .Select(d => new WorkflowDefinitionListItem(
                d.Id, d.Name, d.TriggerModule, d.Version, d.IsActive, d.Stages.Count,
                d.MailCategoryId,
                db.MailCategories.Where(c => c.Id == d.MailCategoryId).Select(c => c.Name).FirstOrDefault(),
                db.WorkflowInstances.Count(i => i.WorkflowDefinitionId == d.Id)))
            .ToListAsync(ct);

    public async Task<Result<WorkflowDefinitionDto>> GetDefinitionAsync(long id, CancellationToken ct = default)
    {
        var def = await db.WorkflowDefinitions.Include(d => d.Stages)
            .FirstOrDefaultAsync(d => d.Id == id && !d.IsDeleted, ct);
        if (def is null) return Result<WorkflowDefinitionDto>.Fail("تعريف سير العمل غير موجود");
        return Result<WorkflowDefinitionDto>.Ok(ToDefinitionDto(def, await RunCountAsync(id, ct)));
    }

    public async Task<Result<WorkflowDefinitionDto>> CreateDefinitionAsync(CreateWorkflowDefinitionRequest r, CancellationToken ct = default)
    {
        if (await CheckDefinitionAsync(r, null, ct) is { } error) return Result<WorkflowDefinitionDto>.Fail(error);

        var def = new WorkflowDefinition();
        ApplyDefinition(def, r);
        def.IsActive = r.IsActive;

        db.WorkflowDefinitions.Add(def);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Created", "WorkflowDefinition", def.Id, def.Name, ct: ct);
        return Result<WorkflowDefinitionDto>.Ok(ToDefinitionDto(def));
    }

    public async Task<Result<WorkflowDefinitionDto>> UpdateDefinitionAsync(long id, CreateWorkflowDefinitionRequest r, CancellationToken ct = default)
    {
        var def = await db.WorkflowDefinitions.Include(d => d.Stages)
            .FirstOrDefaultAsync(d => d.Id == id && !d.IsDeleted, ct);
        if (def is null) return Result<WorkflowDefinitionDto>.Fail("تعريف سير العمل غير موجود");

        // Open tasks and the routing history reference these stages by id; rewriting them would
        // change what a request already in flight, or already decided, was routed through.
        var runs = await RunCountAsync(id, ct);
        if (runs > 0)
            return Result<WorkflowDefinitionDto>.Fail(
                $"لا يمكن تعديل مراحل مسار مرّ عليه {runs} طلب. أوقفه وأنشئ مسارًا جديدًا بالتعديلات.");

        if (await CheckDefinitionAsync(r, id, ct) is { } error) return Result<WorkflowDefinitionDto>.Fail(error);

        var before = $"{def.Name} v{def.Version}, {def.Stages.Count} stages";
        db.WorkflowStages.RemoveRange(def.Stages);
        def.Stages.Clear();
        ApplyDefinition(def, r);
        def.Version += 1;

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Updated", "WorkflowDefinition", def.Id, def.Name,
            oldValues: before, newValues: $"{def.Name} v{def.Version}, {def.Stages.Count} stages", ct: ct);
        return Result<WorkflowDefinitionDto>.Ok(ToDefinitionDto(def));
    }

    public async Task<Result<WorkflowDefinitionDto>> SetDefinitionActiveAsync(long id, bool isActive, CancellationToken ct = default)
    {
        var def = await db.WorkflowDefinitions.Include(d => d.Stages)
            .FirstOrDefaultAsync(d => d.Id == id && !d.IsDeleted, ct);
        if (def is null) return Result<WorkflowDefinitionDto>.Fail("تعريف سير العمل غير موجود");
        if (def.IsActive != isActive)
        {
            // Requests already on the route finish on it; only new ones stop starting.
            def.IsActive = isActive;
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(isActive ? "Activated" : "Deactivated", "WorkflowDefinition", def.Id, def.Name, ct: ct);
        }
        return Result<WorkflowDefinitionDto>.Ok(ToDefinitionDto(def, await RunCountAsync(id, ct)));
    }

    public async Task<Result<bool>> DeleteDefinitionAsync(long id, CancellationToken ct = default)
    {
        var def = await db.WorkflowDefinitions.FirstOrDefaultAsync(d => d.Id == id && !d.IsDeleted, ct);
        if (def is null) return Result<bool>.Fail("تعريف سير العمل غير موجود");

        var runs = await RunCountAsync(id, ct);
        if (runs > 0)
            return Result<bool>.Fail($"مرّ على هذا المسار {runs} طلب، فيبقى للسجل. أوقفه بدل حذفه.");

        // Read-only look at the modules that bind a route by id: deleting it would leave them
        // pointing at nothing, and their requests would fail at submit.
        var linkedTo = new List<string>();
        if (await db.PersonnelActionTypes.AnyAsync(x => x.WorkflowDefinitionId == id && !x.IsDeleted, ct)) linkedTo.Add("أنواع الحركات الإدارية");
        if (await db.LeaveTypes.AnyAsync(x => x.WorkflowDefinitionId == id && !x.IsDeleted, ct)) linkedTo.Add("أنواع الإجازات");
        if (await db.DocumentTypes.AnyAsync(x => x.DefaultWorkflowDefinitionId == id, ct)) linkedTo.Add("أنواع الوثائق");
        if (linkedTo.Count > 0)
            return Result<bool>.Fail($"المسار مربوط بـ: {string.Join("، ", linkedTo)}. افصله عنها أولًا أو أوقفه.");

        def.IsDeleted = true;
        def.DeletedAt = DateTime.UtcNow;
        def.DeletedBy = currentUser.UserId;
        def.IsActive = false;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Deleted", "WorkflowDefinition", def.Id, def.Name, ct: ct);
        return Result<bool>.Ok(true);
    }

    private Task<int> RunCountAsync(long definitionId, CancellationToken ct) =>
        db.WorkflowInstances.CountAsync(i => i.WorkflowDefinitionId == definitionId, ct);

    /// <summary>Structure first (<see cref="WorkflowDefinitionRules"/>), then what needs the database.</summary>
    private async Task<string?> CheckDefinitionAsync(CreateWorkflowDefinitionRequest r, long? selfId, CancellationToken ct)
    {
        if (WorkflowDefinitionRules.Validate(r) is { } error) return error;

        // A mail-triggered route with no تصنيف can never fire: nothing about a composed message
        // would ever select it. Refused at creation rather than left to be discovered later as a
        // route that silently never runs.
        if (r.TriggerModule == InternalMailEntityType && r.MailCategoryId is null)
            return "اختر تصنيف البريد الذي يُشغّل المسار";

        // Two routes with one name are indistinguishable wherever a route is picked from a list
        // (HR action types, leave types).
        var name = r.Name.Trim();
        var other = selfId ?? 0;
        if (await db.WorkflowDefinitions.AnyAsync(d => !d.IsDeleted && d.Id != other && d.Name == name, ct))
            return $"يوجد مسار آخر باسم «{name}». اختر اسمًا مختلفًا.";
        return null;
    }

    private static void ApplyDefinition(WorkflowDefinition def, CreateWorkflowDefinitionRequest r)
    {
        def.Name = r.Name.Trim();
        def.Description = string.IsNullOrWhiteSpace(r.Description) ? null : r.Description.Trim();
        def.TriggerModule = r.TriggerModule;
        def.DocumentTypeId = r.DocumentTypeId;
        def.MailCategoryId = r.MailCategoryId;
        foreach (var s in r.Stages.OrderBy(s => s.Order))
        {
            def.Stages.Add(new WorkflowStage
            {
                Name = s.Name.Trim(),
                Order = s.Order,
                AssigneeType = s.AssigneeType,
                AssigneePositionId = s.AssigneePositionId,
                AssigneeOrgUnitId = s.AssigneeOrgUnitId,
                AssigneeUserId = s.AssigneeUserId,
                ResponseHours = s.ResponseHours,
                EscalateAfterHours = s.EscalateAfterHours,
                EscalateToPositionId = s.EscalateToPositionId,
                AllowedActions = s.AllowedActions == WorkflowActionType.None
                    ? WorkflowActionType.Approve | WorkflowActionType.Reject | WorkflowActionType.Forward | WorkflowActionType.Comment
                    : s.AllowedActions,
                IsFinal = s.IsFinal,
                // Phase 7 routing: only the field the stage's type gives meaning to is kept.
                Type = s.Type,
                ConditionExpression = s.Type == StageType.Conditional ? s.ConditionExpression : null,
                ParallelGroupId = s.Type == StageType.Parallel ? s.ParallelGroupId : null,
                RequiresAllParallelComplete = s.RequiresAllParallelComplete,
                AssignmentType = s.AssignmentType,
                AssignmentExpression = s.AssignmentExpression,
                RequiresCorrespondence = s.RequiresCorrespondence,
                RejectBehavior = s.RejectBehavior,
                ReturnResume = s.ReturnResume,
                MinimumApprovals = s.Type == StageType.Parallel ? s.MinimumApprovals : null,
                Color = NormalizeColor(s.Color),
                IsHrAudit = s.IsHrAudit,
            });
        }
    }

    // ---- Instances ----

    public Task<Result<WorkflowInstanceDto>> StartAsync(StartWorkflowRequest r, CancellationToken ct = default) =>
        StartCoreAsync(r, currentUser.UserId, null, ct);

    public Task<Result<WorkflowInstanceDto>> StartForAsync(StartWorkflowRequest r, long initiatorUserId,
        long? rootInternalMailId = null, CancellationToken ct = default) =>
        StartCoreAsync(r, initiatorUserId, rootInternalMailId, ct);

    private async Task<Result<WorkflowInstanceDto>> StartCoreAsync(StartWorkflowRequest r, long? initiatorUserId,
        long? rootInternalMailId, CancellationToken ct)
    {
        var def = await db.WorkflowDefinitions.Include(d => d.Stages)
            .FirstOrDefaultAsync(d => d.Id == r.WorkflowDefinitionId && d.IsActive, ct);
        if (def is null) return Result<WorkflowInstanceDto>.Fail("تعريف سير العمل غير موجود أو غير مفعّل");
        if (def.Stages.Count == 0) return Result<WorkflowInstanceDto>.Fail("التعريف لا يحتوي على مراحل");

        var instance = new WorkflowInstance
        {
            WorkflowDefinitionId = def.Id,
            EntityType = r.EntityType,
            EntityId = r.EntityId,
            Status = WorkflowStatus.Running,
            StartedAt = DateTime.UtcNow,
            InitiatedByUserId = initiatorUserId,
            // A mail-driven run keeps the correspondence that raised it: every message the engine
            // generates threads under it, so the request and its whole approval chain stay one
            // conversation in المراسلات.
            RootInternalMailId = r.EntityType == InternalMailEntityType ? r.EntityId : rootInternalMailId,
        };
        db.WorkflowInstances.Add(instance);
        await db.SaveChangesAsync(ct);
        if (rootInternalMailId is { } rootId && await db.InternalMails.FirstOrDefaultAsync(m => m.Id == rootId, ct) is { } root)
        {
            root.WorkflowInstanceId = instance.Id;
            root.WorkflowRole = WorkflowMailRole.Origin;
        }

        var ordered = def.Stages.OrderBy(s => s.Order).ToList();
        await OpenStageOrGroupAsync(instance, ordered, ordered[0], ct);
        await db.SaveChangesAsync(ct);
        await FlushStepMailsAsync(instance.Id, ct);
        await AlertIfStrandedAsync(instance, ct);

        await audit.WriteAsync("WorkflowStarted", r.EntityType, r.EntityId, def.Name, ct: ct);
        return await LoadInstanceResultAsync(instance.Id, ct);
    }

    public async Task<Result<WorkflowInstanceDto>> GetInstanceAsync(long id, CancellationToken ct = default)
        => await LoadInstanceResultAsync(id, ct);

    // ---- Internal-mail integration ----

    /// <summary>The trigger: «IF internal mail is created AND تصنيف البريد = X THEN start workflow Y».
    /// Called by the mail service right after a message is composed. Silent when nothing is configured
    /// for that category — most correspondence is not a request.
    ///
    /// Two routes bound to the same category resolve by version, then by id, so an institution that
    /// configures overlapping routes still gets the same run every time.</summary>
    public async Task<WorkflowInstanceDto?> StartForInternalMailAsync(long internalMailId, long? mailCategoryId,
        CancellationToken ct = default)
    {
        if (mailCategoryId is not { } categoryId) return null;

        var defId = await db.WorkflowDefinitions
            .Where(d => d.IsActive && d.TriggerModule == InternalMailEntityType && d.MailCategoryId == categoryId)
            .OrderByDescending(d => d.Version)      // newest published version of the route
            .ThenByDescending(d => d.Id)
            .Select(d => (long?)d.Id)
            .FirstOrDefaultAsync(ct);
        if (defId is not { } definitionId) return null;

        // One run per message: a resubmission resumes the existing instance rather than opening a second.
        if (await db.WorkflowInstances.AnyAsync(i => i.RootInternalMailId == internalMailId, ct)) return null;

        var started = await StartAsync(
            new StartWorkflowRequest(definitionId, InternalMailEntityType, internalMailId), ct);
        if (!started.Succeeded) return null;

        // Stamp the request itself, so opening it shows the run — and so the inbox badges it without
        // having to join through the instance table on every row.
        var root = await db.InternalMails.FirstOrDefaultAsync(m => m.Id == internalMailId, ct);
        if (root is not null)
        {
            root.WorkflowInstanceId = started.Value!.Id;
            root.WorkflowRole = WorkflowMailRole.Origin;
            await db.SaveChangesAsync(ct);
        }
        return started.Value;
    }

    /// <summary>Workflow columns for one page of the inbox, in three queries rather than per row.</summary>
    public async Task<IReadOnlyDictionary<long, WorkflowMailBadge>> BadgesForMailsAsync(
        IReadOnlyCollection<long> internalMailIds, CancellationToken ct = default)
    {
        var empty = (IReadOnlyDictionary<long, WorkflowMailBadge>)new Dictionary<long, WorkflowMailBadge>();
        if (internalMailIds.Count == 0) return empty;

        var mails = await db.InternalMails.IgnoreQueryFilters()
            .Where(m => internalMailIds.Contains(m.Id) && m.WorkflowInstanceId != null)
            .Select(m => new { m.Id, InstanceId = m.WorkflowInstanceId!.Value, m.WorkflowRole })
            .ToListAsync(ct);
        if (mails.Count == 0) return empty;

        var instanceIds = mails.Select(m => m.InstanceId).Distinct().ToList();
        var instances = await db.WorkflowInstances
            .Where(i => instanceIds.Contains(i.Id))
            .Select(i => new
            {
                i.Id,
                i.WorkflowDefinitionId,
                DefinitionName = i.WorkflowDefinition.Name,
                i.Status,
                CurrentStageName = i.CurrentStage != null ? i.CurrentStage.Name : null,
                CurrentOrder = i.CurrentStage != null ? (int?)i.CurrentStage.Order : null,
                TotalSteps = i.WorkflowDefinition.Stages.Count,
            })
            .ToDictionaryAsync(i => i.Id, ct);

        // Which of these runs is waiting on the reader — one query for the page, not one per row.
        var myPositions = await MyPositionIdsAsync(ct);
        var me = currentUser.UserId;
        var open = new[] { WorkflowTaskStatus.Pending, WorkflowTaskStatus.InProgress, WorkflowTaskStatus.Overdue, WorkflowTaskStatus.Escalated };
        var myTasks = await db.WorkflowTasks
            .Where(t => instanceIds.Contains(t.WorkflowInstanceId) && open.Contains(t.Status))
            .Where(t => (t.AssignedToPositionId != null && myPositions.Contains(t.AssignedToPositionId!.Value))
                     || (t.AssignedToUserId != null && t.AssignedToUserId == me))
            .Select(t => new { t.WorkflowInstanceId, t.Id })
            .ToListAsync(ct);
        var taskByInstance = myTasks
            .GroupBy(t => t.WorkflowInstanceId)
            .ToDictionary(g => g.Key, g => g.First().Id);

        var result = new Dictionary<long, WorkflowMailBadge>();
        foreach (var m in mails)
        {
            if (!instances.TryGetValue(m.InstanceId, out var i)) continue;
            // Order is the admin's own numbering and need not start at 1, so the step shown is the
            // stage's rank among its siblings rather than the raw Order value.
            var step = i.CurrentOrder is null ? i.TotalSteps
                : await db.WorkflowStages.CountAsync(x => x.WorkflowDefinitionId == i.WorkflowDefinitionId
                    && x.Order <= i.CurrentOrder, ct);
            taskByInstance.TryGetValue(m.InstanceId, out var myTaskId);
            result[m.Id] = new WorkflowMailBadge(
                i.Id, i.DefinitionName, i.Status.ToString(), i.CurrentStageName,
                step, i.TotalSteps, myTaskId != 0, myTaskId == 0 ? null : myTaskId,
                m.WorkflowRole?.ToString());
        }
        return result;
    }

    /// <summary>Resubmission after «إعادة للتعديل»: the same instance resumes, either at the stage that
    /// asked for the changes or from the beginning, as that stage was configured.</summary>
    public async Task<Result<WorkflowInstanceDto>> ResubmitAsync(long instanceId, string? note,
        CancellationToken ct = default)
    {
        var instance = await db.WorkflowInstances
            .Include(i => i.WorkflowDefinition).ThenInclude(d => d.Stages)
            .FirstOrDefaultAsync(i => i.Id == instanceId, ct);
        if (instance is null) return Result<WorkflowInstanceDto>.Fail("سير العمل غير موجود");
        if (instance.Status != WorkflowStatus.ChangesRequested)
            return Result<WorkflowInstanceDto>.Fail("سير العمل ليس بانتظار تعديل");
        // An approval request is resubmitted from its own module's screen (IApprovalService.ResubmitAsync),
        // which keeps the request and the source record in step with the run.
        if (instance.EntityType == Archiving.Application.Features.Core.IApprovalOutcomeHandler.EntityType)
            return Result<WorkflowInstanceDto>.Fail("يُعاد إرسال طلب الموافقة من شاشة الطلب نفسه");
        if (instance.InitiatedByUserId != currentUser.UserId)
            return Result<WorkflowInstanceDto>.Fail("إعادة الإرسال من حق مُنشئ الطلب وحده");
        return await ResumeCoreAsync(instance, note, ct);
    }

    public async Task<Result<WorkflowInstanceDto>> ResumeForModuleAsync(long instanceId, string? note, CancellationToken ct = default)
    {
        var instance = await db.WorkflowInstances
            .Include(i => i.WorkflowDefinition).ThenInclude(d => d.Stages)
            .FirstOrDefaultAsync(i => i.Id == instanceId, ct);
        if (instance is null) return Result<WorkflowInstanceDto>.Fail("سير العمل غير موجود");
        if (instance.Status != WorkflowStatus.ChangesRequested)
            return Result<WorkflowInstanceDto>.Fail("سير العمل ليس بانتظار تعديل");
        return await ResumeCoreAsync(instance, note, ct);
    }

    private async Task<Result<WorkflowInstanceDto>> ResumeCoreAsync(WorkflowInstance instance, string? note, CancellationToken ct)
    {
        var ordered = instance.WorkflowDefinition.Stages.OrderBy(s => s.Order).ToList();
        if (ordered.Count == 0) return Result<WorkflowInstanceDto>.Fail("التعريف لا يحتوي على مراحل");

        var askedBy = ordered.FirstOrDefault(x => x.Id == instance.ChangesRequestedByStageId);
        var restart = askedBy is null || askedBy.ReturnResume == ReturnResumeMode.RestartFromStart;
        var resume = restart ? ordered[0] : askedBy!;

        instance.Status = WorkflowStatus.Running;
        instance.ChangesRequestedByStageId = null;
        if (!restart && resume.ParallelGroupId is { } group)
        {
            // Resuming inside a committee: members who already approved keep their vote; everyone else
            // (including the member who asked for the changes) is asked again.
            var votes = await LatestVotesAsync(instance.Id, GroupStageIds(ordered, group), ct);
            var approved = votes.Where(IsApproval).Select(t => t.StageId).ToHashSet();
            foreach (var s in ordered.Where(s => s.ParallelGroupId == group && !approved.Contains(s.Id)))
                await OpenTaskForStageAsync(instance, s, ct);
        }
        else
        {
            await OpenStageOrGroupAsync(instance, ordered, resume, ct);
        }
        await db.SaveChangesAsync(ct);
        await FlushStepMailsAsync(instance.Id, ct);

        await audit.WriteAsync("Resubmitted", instance.EntityType, instance.EntityId,
            instance.WorkflowDefinition.Name, newValues: note, ct: ct);
        return await LoadInstanceResultAsync(instance.Id, ct);
    }

    /// <summary>What the correspondence view needs to render its workflow strip: the run, whether this
    /// caller owes it an action, and the timeline.</summary>
    public async Task<WorkflowMailContextDto?> ContextForInternalMailAsync(long internalMailId,
        CancellationToken ct = default)
    {
        var mail = await db.InternalMails.IgnoreQueryFilters()
            .Where(m => m.Id == internalMailId)
            .Select(m => new { m.Id, m.WorkflowInstanceId, m.WorkflowTaskId, m.WorkflowRole, m.ParentId })
            .FirstOrDefaultAsync(ct);
        if (mail is null) return null;

        // A generated message carries its instance directly; an ordinary reply inside the thread does
        // not, so the thread root is asked instead.
        var instanceId = mail.WorkflowInstanceId
            ?? await db.WorkflowInstances.Where(i => i.RootInternalMailId == (mail.ParentId ?? mail.Id))
                .Select(i => (long?)i.Id).FirstOrDefaultAsync(ct);
        if (instanceId is not { } iid) return null;

        var instance = await db.WorkflowInstances
            .Include(i => i.WorkflowDefinition).ThenInclude(d => d.Stages)
            .Include(i => i.CurrentStage)
            .FirstOrDefaultAsync(i => i.Id == iid, ct);
        if (instance is null) return null;

        var ordered = instance.WorkflowDefinition.Stages.OrderBy(s => s.Order).ToList();
        var stepIndex = instance.CurrentStageId is { } cs ? ordered.FindIndex(x => x.Id == cs) + 1 : 0;

        // The caller's own open task on this run — position-based, so it follows the seat.
        var myPositions = await MyPositionIdsAsync(ct);
        var me = currentUser.UserId;
        var open = new[] { WorkflowTaskStatus.Pending, WorkflowTaskStatus.InProgress, WorkflowTaskStatus.Overdue, WorkflowTaskStatus.Escalated };
        var mine = await db.WorkflowTasks.Include(t => t.Stage)
            .Where(t => t.WorkflowInstanceId == iid && open.Contains(t.Status))
            .Where(t => (t.AssignedToPositionId != null && myPositions.Contains(t.AssignedToPositionId!.Value))
                     || (t.AssignedToUserId != null && t.AssignedToUserId == me))
            .OrderBy(t => t.DueAt)
            .FirstOrDefaultAsync(ct);

        return new WorkflowMailContextDto(
            instance.Id, instance.WorkflowDefinitionId, instance.WorkflowDefinition.Name,
            instance.Status.ToString(), instance.RootInternalMailId ?? instance.EntityId,
            instance.CurrentStage?.Name, stepIndex < 1 ? ordered.Count : stepIndex, ordered.Count,
            mail.WorkflowRole?.ToString(),
            mine is not null, mine?.Id, mine?.Stage.AllowedActions.ToString(), mine?.DueAt,
            // An approval request goes back on its path from its own screen, where it is corrected.
            instance.Status == WorkflowStatus.ChangesRequested && instance.InitiatedByUserId == me && !IsApprovalRequest(instance),
            await TimelineAsync(iid, ct));
    }

    /// <summary>The run narrated in order: when it was submitted, who it went to, what each of them did,
    /// and how it ended. Built from the tasks themselves, so it cannot disagree with the run's state.</summary>
    private async Task<IReadOnlyList<WorkflowTimelineEntry>> TimelineAsync(long instanceId, CancellationToken ct)
    {
        var instance = await db.WorkflowInstances.AsNoTracking()
            .FirstOrDefaultAsync(i => i.Id == instanceId, ct);
        if (instance is null) return [];

        var tasks = await db.WorkflowTasks.AsNoTracking().Include(t => t.Stage)
            .Where(t => t.WorkflowInstanceId == instanceId)
            .OrderBy(t => t.CreatedAt).ThenBy(t => t.Id)
            .ToListAsync(ct);

        // Assignees as well as actors: a "Sent" entry names who it went to, and without them the
        // timeline reads «أُرسلت إلى —».
        var userIds = tasks.Select(t => t.CompletedByUserId)
            .Concat(tasks.Select(t => t.AssignedToUserId))
            .Concat(tasks.Select(t => t.StandInForUserId))
            .Concat([instance.InitiatedByUserId])
            .Where(u => u is not null).Select(u => u!.Value).Distinct().ToList();
        var names = await db.Users.Where(u => userIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        string? NameOf(long? id) => id is { } v && names.TryGetValue(v, out var n) ? n : null;
        string? ActingName(long? id, WorkflowTask t) => id == t.AssignedToUserId && NameOf(t.StandInForUserId) is { } absent
            ? $"{NameOf(id)} (بدلاً من {absent}، إجازة)" : NameOf(id);

        var entries = new List<WorkflowTimelineEntry>
        {
            new(instance.StartedAt, "Submitted", "—", NameOf(instance.InitiatedByUserId), null,
                instance.RootInternalMailId),
        };

        var withdrawn = instance.Status == WorkflowStatus.Cancelled && IsApprovalRequest(instance);
        foreach (var t in tasks)
        {
            // Recorded already approved (the same approver on two stages running): it was never sent to anyone, and its
            // row is written after its decision, so "sent" would land below the end of the run (QA 9/12, note 1).
            if (t.CompletedAt is null || t.CreatedAt < t.CompletedAt)
                entries.Add(new WorkflowTimelineEntry(t.CreatedAt, "Sent", t.Stage.Name,
                    ActingName(t.AssignedToUserId, t), null, t.InternalMailId));

            if (t.CompletedAt is not { } done) continue;
            // Closed by the engine, not decided by anyone. A withdrawal has its own line at the end (note 2).
            if (t.ActionTaken == WorkflowActionType.None)
            {
                if (!withdrawn) entries.Add(new WorkflowTimelineEntry(done, "Closed", t.Stage.Name, null, t.Note, t.InternalMailId));
                continue;
            }
            var kind = t.ActionTaken switch
            {
                WorkflowActionType.Approve or WorkflowActionType.Close => "Approved",
                WorkflowActionType.Reject => "Rejected",
                WorkflowActionType.RequestChanges => "ChangesRequested",
                WorkflowActionType.Return => "Returned",
                _ => t.ActionTaken.ToString(),
            };
            entries.Add(new WorkflowTimelineEntry(done, kind, t.Stage.Name,
                ActingName(t.CompletedByUserId, t), t.Note, t.InternalMailId));
        }

        // A rejected run ends with the rejection itself, already told with who rejected it.
        if (instance.CompletedAt is { } end && !entries.Any(e => e.Kind == "Rejected"))
            entries.Add(withdrawn
                ? new WorkflowTimelineEntry(end, "Withdrawn", "—", await WithdrawnByAsync(instance, ct), null, null)
                : new WorkflowTimelineEntry(end, instance.Status == WorkflowStatus.Rejected ? "Rejected" : "Completed", "—", null, null, null));

        var results = await db.InternalMails.AsNoTracking()
            .Where(m => m.WorkflowInstanceId == instanceId && m.WorkflowRole == WorkflowMailRole.Result)
            .OrderBy(m => m.Id).Select(m => new { m.Id, m.MailDate, To = m.Recipients.Select(r => r.TargetName).FirstOrDefault() }).ToListAsync(ct);
        entries.AddRange(results.Select(m => new WorkflowTimelineEntry(m.MailDate, "ResultSent", "—", m.To, null, m.Id)));

        return entries.OrderBy(e => e.At).ToList();
    }

    /// <summary>The requester, or the system administrator who withdrew it for them.</summary>
    private async Task<string?> WithdrawnByAsync(WorkflowInstance instance, CancellationToken ct)
    {
        var by = await db.ApprovalRequests.AsNoTracking().Where(a => a.Id == instance.EntityId).Select(a => a.UpdatedBy).FirstOrDefaultAsync(ct)
            ?? instance.InitiatedByUserId;
        return await db.Users.Where(u => u.Id == by).Select(u => u.FullName).FirstOrDefaultAsync(ct);
    }

    // ---- Worklist ----

    public async Task<IReadOnlyList<WorklistItem>> MyWorklistAsync(CancellationToken ct = default)
    {
        var myPositions = await MyPositionIdsAsync(ct);
        var me = currentUser.UserId;
        var now = DateTime.UtcNow;

        var open = new[] { WorkflowTaskStatus.Pending, WorkflowTaskStatus.InProgress, WorkflowTaskStatus.Overdue, WorkflowTaskStatus.Escalated };

        return await db.WorkflowTasks
            .Include(t => t.Stage)
            .Include(t => t.WorkflowInstance).ThenInclude(i => i.WorkflowDefinition)
            .Where(t => open.Contains(t.Status))
            .Where(t => (t.AssignedToPositionId != null && myPositions.Contains(t.AssignedToPositionId!.Value))
                     || (t.AssignedToUserId != null && t.AssignedToUserId == me))
            .OrderBy(t => t.DueAt)
            .Select(t => new WorklistItem(
                t.Id, t.WorkflowInstanceId,
                t.WorkflowInstance.EntityType, t.WorkflowInstance.EntityId,
                t.WorkflowInstance.WorkflowDefinition.Name, t.Stage.Name,
                t.Status.ToString(), t.DueAt, t.DueAt < now,
                t.Stage.AllowedActions.ToString()))
            .ToListAsync(ct);
    }

    public async Task<Result<WorkflowInstanceDto>> ActOnTaskAsync(long taskId, WorkflowActionRequest r, CancellationToken ct = default)
    {
        // Runs that decide an approval request carry an effect that must commit or roll back with the
        // decision, so they act inside one transaction. Every other run keeps its original behaviour.
        var entityType = await db.WorkflowTasks.Where(t => t.Id == taskId)
            .Select(t => t.WorkflowInstance.EntityType).FirstOrDefaultAsync(ct);
        if (approvalOutcomes is null || entityType != Archiving.Application.Features.Core.IApprovalOutcomeHandler.EntityType)
            return await ActOnTaskCoreAsync(taskId, r, ct);

        try
        {
            return await db.InTransactionAsync(() => ActOnTaskCoreAsync(taskId, r, ct), result => result.Succeeded, ct);
        }
        catch (Archiving.Domain.Common.DomainException ex)
        {
            // The effect refused (e.g. the employee number is now taken): the decision is rolled back
            // and the approver sees why.
            _pendingTaskObjects.Clear();
            return Result<WorkflowInstanceDto>.Fail(ex.Message);
        }
    }

    private async Task<Result<WorkflowInstanceDto>> ActOnTaskCoreAsync(long taskId, WorkflowActionRequest r, CancellationToken ct)
    {
        var task = await db.WorkflowTasks
            .Include(t => t.Stage)
            .Include(t => t.WorkflowInstance).ThenInclude(i => i.WorkflowDefinition).ThenInclude(d => d.Stages)
            .FirstOrDefaultAsync(t => t.Id == taskId, ct);
        if (task is null) return Result<WorkflowInstanceDto>.Fail("المهمة غير موجودة");

        if (task.Status is WorkflowTaskStatus.Completed or WorkflowTaskStatus.Reassigned)
            return Result<WorkflowInstanceDto>.Fail("تم إغلاق هذه المهمة مسبقًا");

        if (!await CallerOwnsTaskAsync(task, ct))
            return Result<WorkflowInstanceDto>.Fail("هذه المهمة ليست ضمن قائمة أعمالك");

        if ((task.Stage.AllowedActions & r.Action) == 0)
            return Result<WorkflowInstanceDto>.Fail("هذا الإجراء غير مسموح في هذه المرحلة");

        // A rejection or a return without a reason tells the requester nothing and leaves the audit
        // trail unable to answer why the request died. Required for both, at every stage.
        if (r.Action is WorkflowActionType.Reject && string.IsNullOrWhiteSpace(r.Note))
            return Result<WorkflowInstanceDto>.Fail("سبب الرفض مطلوب");
        if (r.Action is WorkflowActionType.RequestChanges && string.IsNullOrWhiteSpace(r.Note))
            return Result<WorkflowInstanceDto>.Fail("سبب الإعادة للتعديل مطلوب");
        // Standards §8.2: a return (إرجاع) needs its reason like a rejection does.
        if (r.Action is WorkflowActionType.Return && string.IsNullOrWhiteSpace(r.Note))
            return Result<WorkflowInstanceDto>.Fail("سبب الإرجاع مطلوب");

        // A letterhead edit may not be cleared by the person who made it. The generic engine has
        // no opinion on self-approval — for most modules the assignee is a different seat by
        // construction — but an Organization Admin editing their own department's letterhead would
        // otherwise land the approval task on their own desk, making the review a formality.
        if (task.WorkflowInstance.EntityType == LetterheadService.WorkflowEntityType
            && r.Action is WorkflowActionType.Approve or WorkflowActionType.Close)
        {
            var submittedBy = await db.ReportTemplates
                .Where(t => t.Id == task.WorkflowInstance.EntityId)
                .Select(t => t.UpdatedBy ?? t.CreatedBy)
                .FirstOrDefaultAsync(ct);
            if (submittedBy is not null && submittedBy == currentUser.UserId)
                return Result<WorkflowInstanceDto>.Fail("لا يمكنك اعتماد تعديل ترويسة قمت به بنفسك");
        }

        var instance = task.WorkflowInstance;
        var def = instance.WorkflowDefinition;

        // An approval request is decided by others (QA bug 24: the requester sat on the committee and
        // rejected his own hire). His task stays open, read-only; a committee quorum is reached without it.
        if (r.Action != WorkflowActionType.Comment && currentUser.UserId is { } decider && (await BarredAsync(instance, ct)).Contains(decider))
            return Result<WorkflowInstanceDto>.Fail(instance.InitiatedByUserId == decider
                ? "لا يمكنك اتخاذ قرار في طلب قدّمته بنفسك" : "لا يمكنك اتخاذ قرار في طلب نظّمته أو شاركت فيه");

        // Where a return (or a reject configured to bounce back) goes: the step before this one that the
        // run passed through. A committee is one step, on either side (QA: a member's return went to
        // another member, and a return to a committee reopened only its last member).
        WorkflowStage? previous = null;
        if (r.Action == WorkflowActionType.Return
            || (r.Action == WorkflowActionType.Reject && task.Stage.RejectBehavior == RejectBehavior.ReturnToPreviousStage))
            previous = await PreviousStepAsync(instance.Id, def.Stages.OrderBy(s => s.Order).ToList(), task.Stage, ct);

        // Nothing precedes the first step: completing the task with nowhere to send it would leave
        // the run with no open task at all. (The archive-intake return below has its own meaning.)
        if (r.Action == WorkflowActionType.Return && instance.EntityType != "Document" && previous is null)
            return Result<WorkflowInstanceDto>.Fail("هذه المرحلة الأولى، فلا توجد مرحلة سابقة يُرجَع إليها");

        // ── Scan-to-archive integration: this Document instance carries archive side-effects ──
        var archiveDoc = instance.EntityType == "Document"
            ? await db.Documents.FirstOrDefaultAsync(d => d.Id == instance.EntityId && d.ArchiveWorkflowInstanceId == instance.Id, ct)
            : null;
        if (archiveDoc is not null)
        {
            // A box must be assigned before the final filing step can close.
            if (r.Action == WorkflowActionType.Close && archiveDoc.BoxId is null)
                return Result<WorkflowInstanceDto>.Fail("يجب تخصيص صندوق فيزيائي للوثيقة قبل إنهاء الأرشفة");

            // Return → send the document back to its uploader and cancel the run (re-sendable cleanly).
            if (r.Action == WorkflowActionType.Return)
            {
                if (string.IsNullOrWhiteSpace(r.Note)) return Result<WorkflowInstanceDto>.Fail("سبب الإرجاع مطلوب");
                task.Status = WorkflowTaskStatus.Completed; task.ActionTaken = r.Action; task.Note = r.Note;
                task.CompletedAt = DateTime.UtcNow; task.CompletedByUserId = currentUser.UserId;
                instance.Status = WorkflowStatus.Cancelled; instance.CompletedAt = DateTime.UtcNow;
                instance.CurrentStageId = null; instance.CurrentAssigneePositionId = null;
                archiveDoc.Status = DocumentStatus.PendingArchive;
                archiveDoc.ArchiveReturnReason = r.Note;
                archiveDoc.ArchiveWorkflowInstanceId = null;
                NotifyUser(archiveDoc.CreatedBy, "أُعيدت وثيقتك من قسم الأرشيف", $"السبب: {r.Note} — يُرجى التعديل وإعادة الإرسال.", archiveDoc.Id);
                await db.SaveChangesAsync(ct);
                await audit.WriteAsync("ArchiveReturned", "Document", archiveDoc.Id, archiveDoc.Title, newValues: r.Note, ct: ct);
                return await LoadInstanceResultAsync(instance.Id, ct);
            }
        }

        // Comment / Hold do not complete the task — they annotate or pause it.
        if (r.Action == WorkflowActionType.Comment)
        {
            await audit.WriteAsync("Comment", instance.EntityType, instance.EntityId, def.Name, newValues: r.Note, ct: ct);
            return await LoadInstanceResultAsync(instance.Id, ct);
        }
        if (r.Action == WorkflowActionType.Hold)
        {
            task.Status = WorkflowTaskStatus.InProgress;
            task.Note = r.Note;
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync("Held", instance.EntityType, instance.EntityId, def.Name, newValues: r.Note, ct: ct);
            return await LoadInstanceResultAsync(instance.Id, ct);
        }

        // The "new task" notification that brought the approver here is answered now; left unread it
        // keeps the bell counting work that is already done (QA H03).
        if (currentUser.UserId is { } actor)
        {
            var answered = await db.Notifications
                .Where(n => n.RecipientUserId == actor && !n.IsRead && n.Type == NotificationType.Task
                    && n.EntityType == instance.EntityType && n.EntityId == instance.EntityId)
                .ToListAsync(ct);
            var now = DateTime.UtcNow;
            foreach (var n in answered) { n.IsRead = true; n.ReadAt = now; }
        }

        // Complete the current task (immutable routing history).
        task.Status = WorkflowTaskStatus.Completed;
        task.ActionTaken = r.Action;
        task.Note = r.Note;
        task.CompletedAt = DateTime.UtcNow;
        task.CompletedByUserId = currentUser.UserId;

        var orderedStages = def.Stages.OrderBy(s => s.Order).ToList();

        var eventDocumentId = instance.EntityType == "Document" ? instance.EntityId : (long?)null;
        instance.AddDomainEvent(new WorkflowStageCompletedEvent(
            instance.Id, task.StageId, r.Action.ToString(), task.AssignedToPositionId ?? 0)
        {
            TriggeredByUserId = currentUser.UserId?.ToString(),
        });

        // A "no" inside a committee with a quorum is one vote: the request dies only once the quorum
        // can no longer be reached (QA bug 23).
        var rejectIsVote = r.Action == WorkflowActionType.Reject
            && task.Stage.RejectBehavior != RejectBehavior.ReturnToPreviousStage
            && await QuorumStillReachableAsync(instance.Id, orderedStages, task.Stage, ct);

        switch (r.Action)
        {
            case WorkflowActionType.Reject when rejectIsVote:
                break;

            case WorkflowActionType.Reject
                when task.Stage.RejectBehavior == RejectBehavior.ReturnToPreviousStage && previous is not null:
                // Bounced one step back rather than killed: the previous approver corrects and re-approves,
                // and the run keeps its history. Configured per stage — see RejectBehavior.
                await SendBackAsync(instance, orderedStages, previous, ct);
                break;

            case WorkflowActionType.Reject:
                instance.Status = WorkflowStatus.Rejected;
                instance.CompletedAt = DateTime.UtcNow;
                instance.CurrentStageId = null;
                instance.CurrentAssigneePositionId = null;
                instance.AddDomainEvent(new WorkflowRejectedEvent(instance.Id, eventDocumentId, r.Note)
                {
                    TriggeredByUserId = currentUser.UserId?.ToString(),
                });
                break;

            case WorkflowActionType.RequestChanges:
                // Parked on the requester. Nothing already approved is undone: the instance survives,
                // and ReturnResume decides where a resubmission picks up.
                instance.Status = WorkflowStatus.ChangesRequested;
                instance.ChangesRequestedByStageId = task.StageId;
                instance.CurrentStageId = null;
                instance.CurrentAssigneePositionId = null;
                break;

            case WorkflowActionType.Close:
                instance.Status = WorkflowStatus.Completed;
                instance.CompletedAt = DateTime.UtcNow;
                instance.CurrentStageId = null;
                instance.CurrentAssigneePositionId = null;
                break;

            case WorkflowActionType.Return:
                // Send back to the previous step (if any), otherwise stay.
                if (previous is not null)
                    await SendBackAsync(instance, orderedStages, previous, ct);
                break;

            case WorkflowActionType.Forward when r.ForwardToPositionId is { } pos:
                // Explicit hand-off to another seat within the same stage.
                await OpenTaskForPositionAsync(instance, task.Stage, pos, ct);
                break;

            case WorkflowActionType.Approve:
            case WorkflowActionType.Forward:
                // Advance with conditional-skip + parallel-join handling (Phase 7).
                await AdvanceAfterApprovalAsync(instance, orderedStages, task, eventDocumentId, ct);
                break;
        }

        // A run that ended (approved, rejected, or parked on the requester) leaves no task behind: the
        // other committee members' tasks would otherwise stay in their worklists.
        if (instance.Status != WorkflowStatus.Running)
            await CloseOpenTasksAsync(instance.Id, null, "(أُغلقت — انتهى المسار)", ct);

        // Approval requests: the request's effect runs before the decision is saved, in the same
        // transaction (opened by ActOnTaskAsync), so neither is committed without the other.
        if (approvalOutcomes is not null && instance.EntityType == Archiving.Application.Features.Core.IApprovalOutcomeHandler.EntityType)
            await approvalOutcomes.HandleAsync(instance.EntityId, instance.Status, r.Note, ct);

        if (IsApprovalRequest(instance) && instance.Status == WorkflowStatus.Running
            && r.Action is WorkflowActionType.Approve or WorkflowActionType.Forward)
            await NotifyProgressAsync(instance, task, ct);

        await db.SaveChangesAsync(ct);

        // Correspondence is generated only now, against committed state: the next approver's message
        // and the requester's result can never describe an advance that did not happen.
        await FlushStepMailsAsync(instance.Id, ct);
        await SendOutcomeMailAsync(instance, r.Note, ct);
        if (instance.Status == WorkflowStatus.Running) await AlertIfStrandedAsync(instance, ct);

        await audit.WriteAsync(r.Action.ToString(), instance.EntityType, instance.EntityId, def.Name, newValues: r.Note, ct: ct);

        // Archive-intake completed → mark the document Archived, notify the uploader, fire correspondence.
        if (archiveDoc is not null && instance.Status == WorkflowStatus.Completed)
        {
            archiveDoc.Status = DocumentStatus.Archived;
            archiveDoc.LockedAtUtc ??= DateTime.UtcNow;
            archiveDoc.ArchiveWorkflowInstanceId = null;
            archiveDoc.ArchiveReturnReason = null;
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync("Archived", "Document", archiveDoc.Id, archiveDoc.Title, ct: ct);
            NotifyUser(archiveDoc.CreatedBy, "تمت أرشفة وثيقتك", "اطّلع على الموقع الفيزيائي في تفاصيل الوثيقة.", archiveDoc.Id);
            await db.SaveChangesAsync(ct);
        }

        return await LoadInstanceResultAsync(instance.Id, ct);
    }

    /// <summary>Queue an in-app notification for a single user (no-op if the user is unknown).</summary>
    private void NotifyUser(long? userId, string title, string body, long documentId)
    {
        if (userId is not { } uid) return;
        db.Notifications.Add(new Notification
        {
            RecipientUserId = uid, Title = title, Body = body,
            Type = NotificationType.Info, Channels = NotificationChannel.InApp,
            EntityType = "Document", EntityId = documentId,
        });
    }

    // ---- helpers ----

    private async Task<List<long>> MyPositionIdsAsync(CancellationToken ct)
    {
        var me = currentUser.UserId;
        if (me is null) return [];
        // Own seats plus any positions currently delegated to me (Phase 5).
        return await delegations.GetEffectivePositionIdsForUserAsync(me.Value, ct);
    }

    private async Task<bool> CallerOwnsTaskAsync(WorkflowTask task, CancellationToken ct)
    {
        var me = currentUser.UserId;
        if (task.AssignedToUserId == me && me is not null) return true;
        if (me is null || task.AssignedToPositionId is not { } pos) return false;
        // The seat's occupant, or whoever the seat is delegated to now: the same people whose worklist shows it.
        return await db.Positions.AnyAsync(p => p.Id == pos && (p.CurrentOccupantUserId ?? p.ActingUserId) == me, ct)
            || (await MyPositionIdsAsync(ct)).Contains(pos);
    }

    /// <summary>Resolves the stage's responsible seat + occupant and opens a task there.</summary>
    private async Task OpenTaskForStageAsync(WorkflowInstance instance, WorkflowStage stage, CancellationToken ct)
    {
        var (positionId, userId) = await ResolveStageAsync(instance, stage, ct);
        await OpenTaskCoreAsync(instance, stage, positionId, userId, ct);
    }

    private async Task<(long? PositionId, long? UserId)> ResolveStageAsync(WorkflowInstance instance, WorkflowStage stage, CancellationToken ct)
    {
        if (stage.AssignmentType != DynamicAssignmentType.Static) return await ResolveDynamicAssigneeAsync(instance, stage, ct);
        var assigned = await ResolveAssigneeAsync(stage, ct);
        // A committee member's place is theirs: the requester's own vote stays open and unused, and the rest decide.
        return IsApprovalRequest(instance) && stage.ParallelGroupId is null ? await AboveIfIdleAsync(instance, assigned, ct) : assigned;
    }

    /// <summary>
    /// The Authority's rule for a stage fixed to one seat or person: when that is the requester himself, the
    /// manager above decides instead; a vacant seat or a switched-off account passes up the same way (QA 43,
    /// 65, 70). With nobody above able to decide, the stage stays where it was and is reported as stranded.
    /// </summary>
    private async Task<(long? PositionId, long? UserId)> AboveIfIdleAsync(
        WorkflowInstance instance, (long? PositionId, long? UserId) assigned, CancellationToken ct)
    {
        var barred = await BarredAsync(instance, ct);
        if (await Approvers.CanActAsync(db, assigned.PositionId, assigned.UserId, barred, ct)) return assigned;

        // A named person is placed by the seat they hold, a manager's seat before any other.
        var seat = assigned.PositionId ?? (assigned.UserId is { } holder
            ? await db.Positions.Where(p => p.CurrentOccupantUserId == holder)
                .OrderByDescending(p => db.OrgUnits.Any(u => u.ManagerPositionId == p.Id)).ThenBy(p => p.Id)
                .Select(p => (long?)p.Id).FirstOrDefaultAsync(ct)
            : null);
        if (seat is { } s && await SeatClimb.AboveAsync(db, s, barred, ct) is { Occupant: { } above } found
            && await Approvers.CanActAsync(db, null, above, barred, ct))
            return (found.Seat, above);

        // Holding no seat, they still belong to a department.
        if (seat is null && assigned.UserId is { } person
            && await db.Users.Where(u => u.Id == person).Select(u => u.OrgUnitId).FirstOrDefaultAsync(ct) is { } unit
            && await ClimbToActingSeatAsync(unit, barred, ct) is { UserId: { } head } climbed
            && await Approvers.CanActAsync(db, null, head, barred, ct))
            return climbed;
        return assigned;
    }

    /// <summary>Phase 7 dynamic assignment: resolves the seat from the org hierarchy relative to the
    /// originator/document owner, then climbs to the first seat that can act (see
    /// <see cref="ClimbToActingSeatAsync"/>). Falls back to the stage's static config if no seat is found.</summary>
    private async Task<(long? PositionId, long? UserId)> ResolveDynamicAssigneeAsync(
        WorkflowInstance instance, WorkflowStage stage, CancellationToken ct)
    {
        long? start = await OriginatorOrgUnitAsync(instance, ct);

        if (stage.AssignmentType == DynamicAssignmentType.OrgHierarchy)
        {
            var levels = ParseLevels(stage.AssignmentExpression);
            for (var i = 0; i < levels && start is { } c; i++)
                start = await db.OrgUnits.Where(u => u.Id == c).Select(u => u.ParentId).FirstOrDefaultAsync(ct);
        }
        else if (stage.AssignmentType == DynamicAssignmentType.GeneralDirector)
        {
            start = start is { } u ? await GeneralDirectorateOfAsync(u, ct) : null;
        }
        else if (stage.AssignmentType is not (DynamicAssignmentType.DepartmentHead or DynamicAssignmentType.DocumentOwnerDepartment))
        {
            start = null;
        }

        // On an approval request the requester never approves himself (WorkflowService refuses it), so
        // his own seat is passed over rather than handed a task he cannot act on.
        var seat = start is { } unitId ? await ClimbToActingSeatAsync(unitId, await BarredAsync(instance, ct), ct) : null;
        return seat ?? await ResolveAssigneeAsync(stage, ct);   // fail-safe fallback
    }

    /// <summary>
    /// From a unit up the structure, the first manager seat someone can act from: filled, by an account that is
    /// not switched off, and not one of <paramref name="skip"/>. A vacant head moves the request to the head above (e.g. a section
    /// without a head → its department's manager → the unit's director). When nothing above can act,
    /// the first seat found is returned, vacant or not, so the request waits on its proper desk and
    /// escalation picks it up. Absence on leave is not this: the seat's delegate already sees its tasks.
    /// </summary>
    private async Task<(long? PositionId, long? UserId)?> ClimbToActingSeatAsync(long unitId, IReadOnlyCollection<long> skip, CancellationToken ct)
    {
        (long? PositionId, long? UserId)? first = null;
        var seen = new HashSet<long>();
        for (long? cur = unitId; cur is { } id && seen.Add(id);)
        {
            var unit = await db.OrgUnits.Where(u => u.Id == id)
                .Select(u => new { u.ParentId, u.ManagerPositionId }).FirstOrDefaultAsync(ct);
            if (unit is null) break;
            if (unit.ManagerPositionId is { } seat)
            {
                var occupant = await OccupantOfAsync(seat, ct);
                first ??= (seat, occupant);
                if (occupant is { } o && !skip.Contains(o) && !await Approvers.IsOffAsync(db, o, ct)) return (seat, occupant);
            }
            cur = unit.ParentId;
        }
        return first;
    }

    /// <summary>
    /// The general directorate (إدارة عامة) <paramref name="unitId"/> sits in — itself or its nearest such
    /// ancestor. Units outside every general directorate (the head's office, advisors, units reporting to
    /// the head) fall to the top of the structure, so their requests end with the head of the authority.
    /// </summary>
    private async Task<long?> GeneralDirectorateOfAsync(long unitId, CancellationToken ct)
    {
        long? top = null;
        var seen = new HashSet<long>();
        for (long? cur = unitId; cur is { } id && seen.Add(id);)
        {
            var unit = await db.OrgUnits.Where(u => u.Id == id).Select(u => new { u.ParentId, u.Type }).FirstOrDefaultAsync(ct);
            if (unit is null) break;
            if (unit.Type == OrgUnitType.GeneralDirectorate) return id;
            top = id;
            cur = unit.ParentId;
        }
        return top;
    }

    private async Task<long?> OriginatorOrgUnitAsync(WorkflowInstance instance, CancellationToken ct)
    {
        if (instance.EntityType == "Document")
            return await db.Documents.IgnoreQueryFilters().Where(d => d.Id == instance.EntityId)
                .Select(d => (long?)d.OwningOrgUnitId).FirstOrDefaultAsync(ct);
        // An account set up without a department still has one through the employee it is linked to.
        if (instance.InitiatedByUserId is { } u)
            return await db.Users.Where(x => x.Id == u).Select(x => x.OrgUnitId).FirstOrDefaultAsync(ct)
                ?? await db.Employees.Where(e => e.UserId == u).Select(e => (long?)e.OrgUnitId).FirstOrDefaultAsync(ct);
        return null;
    }

    private static int ParseLevels(string? expression)
    {
        if (string.IsNullOrWhiteSpace(expression)) return 1;
        try
        {
            using var d = System.Text.Json.JsonDocument.Parse(expression);
            return d.RootElement.TryGetProperty("levels", out var l) && l.TryGetInt32(out var n) && n > 0 ? n : 1;
        }
        catch { return 1; }
    }

    /// <summary>
    /// An approver on approved leave today does not get the task: it goes to whoever covers for them
    /// (HR setting: the substitute named on their leave, and/or the manager above; or nobody, and the
    /// task waits). A seat with an active delegation is left alone, its delegate already sees its tasks.
    /// The new approver is checked the same way, a few hops at most.
    /// </summary>
    private async Task<(long? PositionId, long? UserId)> CoverForAbsentAsync(
        WorkflowInstance instance, long? positionId, long? userId, CancellationToken ct)
    {
        if (absence is null || userId is null) return (positionId, userId);
        var barred = await BarredAsync(instance, ct);
        var now = DateTime.UtcNow;
        var (pos, user) = (positionId, userId);
        for (var hop = 0; hop < 5 && user is { } uid; hop++)
        {
            if (pos is { } p && await db.PositionDelegations.AnyAsync(d => d.FromPositionId == p && d.IsActive
                    && d.StartDate <= now && d.EndDate >= now, ct))
                break;
            if (await absence.StandInAsync(uid, ct) is not { } standIn) break;
            if (standIn.SubstituteUserId is { } sub && sub != uid && !barred.Contains(sub))
            {
                user = sub;
                break;
            }
            if (!standIn.GoUp || pos is not { } seat
                || await SeatClimb.AboveAsync(db, seat, barred, ct) is not { Occupant: not null } above)
                break;
            (pos, user) = (above.Seat, above.Occupant);
        }
        if (user != userId)
            await audit.WriteAsync("RoutedAroundAbsence", instance.EntityType, instance.EntityId,
                "غياب المعتمد", newValues: $"user {userId} → {user}", ct: ct);
        return (pos, user);
    }

    private async Task OpenTaskForPositionAsync(WorkflowInstance instance, WorkflowStage stage, long positionId, CancellationToken ct)
    {
        var occupant = await db.Positions.Where(p => p.Id == positionId)
            .Select(p => p.CurrentOccupantUserId ?? p.ActingUserId).FirstOrDefaultAsync(ct);
        await OpenTaskCoreAsync(instance, stage, positionId, occupant, ct);
    }

    private async Task OpenTaskCoreAsync(WorkflowInstance instance, WorkflowStage stage, long? positionId, long? userId, CancellationToken ct)
    {
        var asked = userId;
        (positionId, userId) = await CoverForAbsentAsync(instance, positionId, userId, ct);
        var due = DateTime.UtcNow.AddHours(stage.ResponseHours);
        var task = new WorkflowTask
        {
            WorkflowInstanceId = instance.Id,
            StageId = stage.Id,
            AssignedToPositionId = positionId,
            AssignedToUserId = userId,
            StandInForUserId = asked != userId ? asked : null,
            Status = WorkflowTaskStatus.Pending,
            DueAt = due,
        };
        db.WorkflowTasks.Add(task);
        _pendingTaskObjects.Add(task);

        instance.CurrentStageId = stage.Id;
        instance.CurrentAssigneePositionId = positionId;
        instance.DueAt = due;

        // The requester sitting on his own request's path cannot act on it, so is not told to.
        if (userId is { } uid && !(await BarredAsync(instance, ct)).Contains(uid)) await NotifyAssigneeAsync(instance, stage, uid, ct);
    }

    /// <summary>Tells the requester that a stage approved and where the request went. A vote that moved nothing on (one
    /// member of a committee) says nothing.</summary>
    private async Task NotifyProgressAsync(WorkflowInstance instance, WorkflowTask done, CancellationToken ct)
    {
        if (_pendingTaskObjects.Count == 0 || instance.InitiatedByUserId is not { } requester || requester == currentUser.UserId) return;
        var request = await db.ApprovalRequests.Where(a => a.Id == instance.EntityId)
            .Select(a => new { a.Number, a.Title, a.RequestType, a.SourceId }).FirstOrDefaultAsync(ct);
        if (request is null) return;
        var ids = _pendingTaskObjects.Select(t => t.StageId).ToList();
        var next = await db.WorkflowStages.Where(s => ids.Contains(s.Id)).OrderBy(s => s.Order).Select(s => s.Name).ToListAsync(ct);
        db.Notifications.Add(new Notification
        {
            RecipientUserId = requester,
            Title = $"وافق «{done.Stage.Name}» على طلبك {request.Number}",
            Body = $"{request.Title}. بانتظار: {string.Join("، ", next)}.",
            Type = NotificationType.Info,
            Channels = NotificationChannel.InApp,
            EntityType = Core.ApprovalOutcomeHandler.ProgressEntityPrefix + request.RequestType,
            EntityId = request.SourceId,
        });
    }

    private async Task NotifyAssigneeAsync(WorkflowInstance instance, WorkflowStage stage, long userId, CancellationToken ct)
    {
        // An approval says which request it is: the same text reaches the approver by e-mail.
        var request = IsApprovalRequest(instance)
            ? await db.ApprovalRequests.Where(a => a.Id == instance.EntityId).Select(a => new { a.Number, a.Title }).FirstOrDefaultAsync(ct)
            : null;
        await NotifyAsync(userId,
            request is null ? $"مهمة جديدة: {stage.Name}" : $"طلب بانتظار اعتمادك {request.Number}",
            request is null ? $"لديك معاملة بانتظار إجراءك في مرحلة \"{stage.Name}\"." : $"{request.Title}. المرحلة: {stage.Name}.",
            instance.EntityType, instance.EntityId, ct);
    }

    // ---- requests nobody can decide ----

    /// <summary>Entity type of the alert about a request with no approver; its id is the request's.</summary>
    public const string StrandedEntityType = "StrandedRequest";

    private static bool IsApprovalRequest(WorkflowInstance instance) =>
        instance.EntityType == Archiving.Application.Features.Core.IApprovalOutcomeHandler.EntityType;

    private readonly Dictionary<(long Run, long? Requester), IReadOnlyCollection<long>> _barred = [];

    /// <summary>Who may not decide the run: the requester and whoever had a hand in it, on an approval request only. Set
    /// once, when the request is sent.</summary>
    private async Task<IReadOnlyCollection<long>> BarredAsync(WorkflowInstance instance, CancellationToken ct) =>
        _barred.TryGetValue((instance.Id, instance.InitiatedByUserId), out var known) && instance.Id != 0 ? known
            : _barred[(instance.Id, instance.InitiatedByUserId)] = await Approvers.BarredAsync(db, instance, ct);

    /// <summary>
    /// Looks again at the approval requests waiting on nobody: a unit without a head, a vacant seat with no one
    /// above it, an account since switched off. Once the structure is corrected the request goes to the right
    /// person by itself; until then the administrators have been told. Run by the escalation sweep.
    /// </summary>
    internal async Task<int> RerouteStrandedAsync(CancellationToken ct)
    {
        var open = new[] { WorkflowTaskStatus.Pending, WorkflowTaskStatus.InProgress, WorkflowTaskStatus.Overdue, WorkflowTaskStatus.Escalated };
        const string approval = Archiving.Application.Features.Core.IApprovalOutcomeHandler.EntityType;
        var waiting = await db.WorkflowTasks
            .Include(t => t.Stage).Include(t => t.WorkflowInstance)
            .Where(t => t.CompletedAt == null && open.Contains(t.Status)
                && t.WorkflowInstance.EntityType == approval && t.WorkflowInstance.Status == WorkflowStatus.Running
                && (t.AssignedToUserId == null || t.AssignedToUserId == t.WorkflowInstance.InitiatedByUserId
                    || db.ApprovalRequests.Any(a => a.Id == t.WorkflowInstance.EntityId && a.BarredUserIds != null)
                    || !db.Users.Any(u => u.Id == t.AssignedToUserId && u.IsActive)))
            .OrderBy(t => t.Id).ToListAsync(ct);

        var moved = 0;
        foreach (var task in waiting)
        {
            var instance = task.WorkflowInstance;
            var barred = await BarredAsync(instance, ct);
            if (task.AssignedToUserId is { } has && await Approvers.CanActAsync(db, null, has, barred, ct)) continue;
            // The seat it already waits on, if somebody sits there now; else the stage worked out afresh.
            var seat = task.AssignedToPositionId;
            var person = seat is { } s ? await OccupantOfAsync(s, ct) : null;
            if (!await Approvers.CanActAsync(db, null, person, barred, ct))
            {
                if (await Approvers.CanActAsync(db, seat, null, barred, ct)) continue;   // its delegate has it
                (seat, person) = await ResolveStageAsync(instance, task.Stage, ct);
            }
            if (person is { } p && await Approvers.CanActAsync(db, null, p, barred, ct))
            {
                (seat, person) = await CoverForAbsentAsync(instance, seat, p, ct);
                task.AssignedToPositionId = seat;
                task.AssignedToUserId = person;
                task.Status = WorkflowTaskStatus.Pending;
                task.IsEscalated = false;
                task.EscalatedAt = null;
                // The clock starts now: nobody has had the request yet.
                task.DueAt = DateTime.UtcNow.AddHours(task.Stage.ResponseHours);
                instance.DueAt = task.DueAt;
                instance.CurrentAssigneePositionId = seat;
                await NotifyAssigneeAsync(instance, task.Stage, person ?? p, ct);
                await db.SaveChangesAsync(ct);
                await mailRouter.SendStepAsync(instance.Id, task.Id, ct);
                await audit.WriteAsync("ApproverFound", instance.EntityType, instance.EntityId, task.Stage.Name, newValues: $"user {person}", ct: ct);
                moved++;
                continue;
            }
            await AlertIfStrandedAsync(instance, ct);
        }
        return moved;
    }

    /// <summary>Tells the administrators, once per stop, that a request has nobody to decide it. A committee is
    /// not stuck while another member can still vote.</summary>
    private async Task AlertIfStrandedAsync(WorkflowInstance instance, CancellationToken ct)
    {
        if (!IsApprovalRequest(instance)) return;
        var tasks = await db.WorkflowTasks.Include(t => t.Stage)
            .Where(t => t.WorkflowInstanceId == instance.Id && t.CompletedAt == null).OrderBy(t => t.Id).ToListAsync(ct);
        if (tasks.Count == 0) return;
        var barred = await BarredAsync(instance, ct);
        foreach (var t in tasks)
            if (await Approvers.CanActAsync(db, t.AssignedToPositionId, t.AssignedToUserId, barred, ct)) return;

        var since = tasks.Min(t => t.CreatedAt);
        if (await db.Notifications.AnyAsync(n => n.EntityType == StrandedEntityType && n.EntityId == instance.EntityId && n.CreatedAt >= since, ct)) return;

        var request = await db.ApprovalRequests.Where(a => a.Id == instance.EntityId).Select(a => new { a.Number, a.Title }).FirstOrDefaultAsync(ct);
        var task = tasks[0];
        var why = await WhyStrandedAsync(instance, task, ct);
        var admins = await db.UserRoles.Where(r => r.Role.Name == "System Administrator" && r.User.IsActive).Select(r => r.UserId).Distinct().ToListAsync(ct);
        foreach (var admin in admins)
            db.Notifications.Add(new Notification
            {
                RecipientUserId = admin,
                Title = $"طلب بلا معتمد {request?.Number}",
                Body = $"{request?.Title}. المرحلة: {task.Stage.Name}. {why} بعد تصحيحه ينتقل الطلب تلقائياً.",
                Type = NotificationType.Warning, Channels = NotificationChannel.InApp,
                EntityType = StrandedEntityType, EntityId = instance.EntityId,
            });
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("ApproverMissing", instance.EntityType, instance.EntityId, task.Stage.Name, newValues: why, ct: ct);
    }

    private async Task<string> WhyStrandedAsync(WorkflowInstance instance, WorkflowTask task, CancellationToken ct)
    {
        if (task.AssignedToUserId is { } u && (await BarredAsync(instance, ct)).Contains(u))
            return instance.InitiatedByUserId == u ? "لا معتمد فوق مقدّم الطلب نفسه."
                : "المعتمد نظّم الطلب أو شارك فيه، ولا مدير فوقه له حساب فعّال. عيّن شاغلاً للمقعد الأعلى.";
        if (task.AssignedToPositionId is { } seat)
        {
            var title = await db.Positions.Where(p => p.Id == seat).Select(p => p.Title).FirstOrDefaultAsync(ct);
            return $"المقعد «{title}» شاغر، أو حساب شاغله معطّل.";
        }
        if (task.AssignedToUserId is not null) return "حساب المعتمد معطّل.";
        if (task.Stage.AssignmentType == DynamicAssignmentType.Static) return "المسؤول عن المرحلة غير محدد في مسار العمل.";
        return await OriginatorOrgUnitAsync(instance, ct) is null
            ? "حساب مقدّم الطلب غير مرتبط بوحدة تنظيمية."
            : "لا مدير معرّفاً في الهيكل لهذه المرحلة ولا فوقها.";
    }

    /// <summary>Advances the run after an approval/forward: applies parallel joins, skips conditional stages
    /// whose condition is false, opens the next stage(s), or completes the run. Sequential stages with no
    /// parallel group behave exactly as before.</summary>
    private async Task AdvanceAfterApprovalAsync(
        WorkflowInstance instance, List<WorkflowStage> orderedStages, WorkflowTask completedTask,
        long? eventDocumentId, CancellationToken ct)
    {
        var completedStage = completedTask.Stage;
        var currentIndex = orderedStages.FindIndex(s => s.Id == completedTask.StageId);

        // --- Parallel join ---
        if (completedStage.ParallelGroupId is { } groupId)
        {
            var groupStageIds = GroupStageIds(orderedStages, groupId);
            // Each member's current vote — including the one being cast now, which is not saved yet.
            var votes = await LatestVotesAsync(instance.Id, groupStageIds, ct);
            var approvals = votes.Count(IsApproval);
            var stillOpen = votes.Any(t => t.CompletedAt == null);

            if (QuorumOf(orderedStages, groupId) is { } needed)
            {
                if (approvals < needed) return;
                await CloseOpenTasksAsync(instance.Id, groupStageIds,
                    $"(تم تجاوزها — اكتمل النصاب {needed} من {groupStageIds.Count})", ct);
            }
            else if (completedStage.RequiresAllParallelComplete)
            {
                // AND join: wait until every parallel task in the group is completed.
                if (stillOpen) return;
            }
            else
            {
                // OR join: the first approval releases; the rest are closed as superseded.
                await CloseOpenTasksAsync(instance.Id, groupStageIds, "(تم تجاوزها — اكتمل مسار متوازٍ)", ct);
            }

            currentIndex = orderedStages.FindLastIndex(s => s.ParallelGroupId == groupId);
        }

        if (completedStage.IsFinal) { CompleteInstance(instance, eventDocumentId); return; }

        var context = await BuildConditionContextAsync(instance, completedTask, ct);
        var nextIndex = NextOpenableIndex(orderedStages, currentIndex, context);
        if (nextIndex < 0) { CompleteInstance(instance, eventDocumentId); return; }

        var next = orderedStages[nextIndex];
        if (await ApprovedAgainBySameAsync(instance, next, completedTask, ct) is { } carried)
        {
            await AdvanceAfterApprovalAsync(instance, orderedStages, carried, eventDocumentId, ct);
            return;
        }
        await OpenStageOrGroupAsync(instance, orderedStages, next, ct);
    }

    /// <summary>
    /// A stage of an approval request that lands on the person who just approved the step before, however the two were
    /// chosen (a department reporting straight to its general director, a manager standing in for an absent one), is not
    /// asked twice: it is recorded as approved by them and the run moves on (QA 72). Elsewhere only a general-director
    /// stage is. Returns that recorded task, or null when the stage opens normally.
    /// </summary>
    private async Task<WorkflowTask?> ApprovedAgainBySameAsync(
        WorkflowInstance instance, WorkflowStage next, WorkflowTask completedTask, CancellationToken ct)
    {
        if (next.ParallelGroupId is not null || completedTask.CompletedByUserId is not { } approver
            || (!IsApprovalRequest(instance) && next.AssignmentType != DynamicAssignmentType.GeneralDirector))
            return null;
        var (positionId, userId) = await ResolveStageAsync(instance, next, ct);
        var asked = userId;
        if (userId != approver) (positionId, userId) = await CoverForAbsentAsync(instance, positionId, userId, ct);
        if (userId != approver) return null;

        var now = DateTime.UtcNow;
        var task = new WorkflowTask
        {
            WorkflowInstanceId = instance.Id, StageId = next.Id, Stage = next,
            AssignedToPositionId = positionId, AssignedToUserId = approver, StandInForUserId = asked != approver ? asked : null,
            Status = WorkflowTaskStatus.Completed, ActionTaken = WorkflowActionType.Approve,
            Note = "(اعتُمدت تلقائياً — المعتمد نفسه في المرحلة السابقة)",
            DueAt = now, CompletedAt = now, CompletedByUserId = approver,
        };
        db.WorkflowTasks.Add(task);
        instance.CurrentStageId = next.Id;
        instance.CurrentAssigneePositionId = positionId;
        return task;
    }

    /// <summary>The step before <paramref name="stage"/>'s step that this run passed through, or null
    /// when there is none. A parallel group is one step; a conditional stage the run skipped is none.</summary>
    private async Task<WorkflowStage?> PreviousStepAsync(long instanceId, List<WorkflowStage> orderedStages,
        WorkflowStage stage, CancellationToken ct)
    {
        var start = stage.ParallelGroupId is { } g
            ? orderedStages.FindIndex(s => s.ParallelGroupId == g)
            : orderedStages.FindIndex(s => s.Id == stage.Id);
        if (start <= 0) return null;
        var visited = (await db.WorkflowTasks.Where(t => t.WorkflowInstanceId == instanceId)
            .Select(t => t.StageId).Distinct().ToListAsync(ct)).ToHashSet();
        for (var i = start - 1; i >= 0; i--)
            if (visited.Contains(orderedStages[i].Id)) return orderedStages[i];
        return null;
    }

    /// <summary>Sends the run back to <paramref name="previous"/>'s step: whatever is still open here
    /// (the rest of a committee) closes, and a committee being returned to votes again in full.</summary>
    private async Task SendBackAsync(WorkflowInstance instance, List<WorkflowStage> orderedStages,
        WorkflowStage previous, CancellationToken ct)
    {
        await CloseOpenTasksAsync(instance.Id, null, "(أُغلقت — أُرجع الطلب لمرحلة سابقة)", ct);
        await OpenStageOrGroupAsync(instance, orderedStages, previous, ct);
    }

    /// <summary>Opens a stage, or — when it belongs to a parallel group — every stage of the group.</summary>
    private async Task OpenStageOrGroupAsync(WorkflowInstance instance, List<WorkflowStage> orderedStages,
        WorkflowStage stage, CancellationToken ct)
    {
        if (stage.ParallelGroupId is { } group)
            foreach (var ps in orderedStages.Where(s => s.ParallelGroupId == group))
                await OpenTaskForStageAsync(instance, ps, ct);
        else
            await OpenTaskForStageAsync(instance, stage, ct);
    }

    private static HashSet<long> GroupStageIds(List<WorkflowStage> orderedStages, int groupId) =>
        orderedStages.Where(s => s.ParallelGroupId == groupId).Select(s => s.Id).ToHashSet();

    /// <summary>The group's quorum ("2 of 3"), read from whichever stage carries it — an admin setting it
    /// on one stage means it for the group. Null when unset or not below the group size (then the
    /// all/any flag decides).</summary>
    private static int? QuorumOf(List<WorkflowStage> orderedStages, int groupId)
    {
        var group = orderedStages.Where(s => s.ParallelGroupId == groupId).ToList();
        var quorum = group.Select(s => s.MinimumApprovals).FirstOrDefault(v => v is > 0);
        return quorum is { } q && q < group.Count ? q : null;
    }

    private static bool IsApproval(WorkflowTask t) =>
        t.CompletedAt != null && t.ActionTaken is WorkflowActionType.Approve or WorkflowActionType.Close;

    /// <summary>The latest task of each stage in the group: that member's current vote. A member asked
    /// again (resubmission, or a reject bounced back) is judged on the newest task only.
    /// Tracked tasks come back with their in-memory state, so a decision made in this call counts.</summary>
    private async Task<List<WorkflowTask>> LatestVotesAsync(long instanceId, HashSet<long> groupStageIds, CancellationToken ct)
    {
        var tasks = await db.WorkflowTasks
            .Where(t => t.WorkflowInstanceId == instanceId && groupStageIds.Contains(t.StageId))
            .ToListAsync(ct);
        return tasks.GroupBy(t => t.StageId).Select(g => g.OrderByDescending(t => t.Id).First()).ToList();
    }

    /// <summary>True when the stage sits in a committee with a quorum that the open members can still
    /// reach after this rejection.</summary>
    private async Task<bool> QuorumStillReachableAsync(long instanceId, List<WorkflowStage> orderedStages,
        WorkflowStage stage, CancellationToken ct)
    {
        if (stage.ParallelGroupId is not { } group || QuorumOf(orderedStages, group) is not { } needed) return false;
        var votes = await LatestVotesAsync(instanceId, GroupStageIds(orderedStages, group), ct);
        return votes.Count(IsApproval) + votes.Count(t => t.CompletedAt == null) >= needed;
    }

    /// <summary>Closes a run's still-open tasks (all of them, or one group's), so they leave every worklist
    /// at the moment the run moves on, and clears the "new task" notifications that pointed at them.</summary>
    private async Task CloseOpenTasksAsync(long instanceId, HashSet<long>? stageIds, string note, CancellationToken ct)
    {
        // Loaded without a status filter: the database still sees a task decided in this call as open.
        var tasks = await db.WorkflowTasks.Include(t => t.WorkflowInstance)
            .Where(t => t.WorkflowInstanceId == instanceId).ToListAsync(ct);
        var remaining = tasks.Where(t => t.CompletedAt == null && (stageIds is null || stageIds.Contains(t.StageId))).ToList();
        if (remaining.Count == 0) return;

        var now = DateTime.UtcNow;
        foreach (var rem in remaining)
        {
            rem.Status = WorkflowTaskStatus.Completed;
            rem.CompletedAt = now;
            rem.Note = note;
        }

        var instance = remaining[0].WorkflowInstance;
        var users = remaining.Where(t => t.AssignedToUserId != null).Select(t => t.AssignedToUserId!.Value).ToList();
        if (users.Count == 0) return;
        var stale = await db.Notifications
            .Where(n => users.Contains(n.RecipientUserId) && !n.IsRead && n.Type == NotificationType.Task
                && n.EntityType == instance.EntityType && n.EntityId == instance.EntityId)
            .ToListAsync(ct);
        foreach (var n in stale) { n.IsRead = true; n.ReadAt = now; }
    }

    public async Task<Result<bool>> CancelRunAsync(long instanceId, string reason, CancellationToken ct = default)
    {
        var instance = await db.WorkflowInstances.FirstOrDefaultAsync(i => i.Id == instanceId, ct);
        if (instance is null) return Result<bool>.Fail("سير العمل غير موجود");
        if (instance.Status is not (WorkflowStatus.Running or WorkflowStatus.ChangesRequested))
            return Result<bool>.Fail("سير العمل منتهٍ");

        await CloseOpenTasksAsync(instance.Id, null, "(أُغلقت — سُحب الطلب)", ct);
        instance.Status = WorkflowStatus.Cancelled;
        instance.CompletedAt = DateTime.UtcNow;
        instance.CurrentStageId = null;
        instance.CurrentAssigneePositionId = null;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Cancelled", instance.EntityType, instance.EntityId, null, newValues: reason, ct: ct);
        return Result<bool>.Ok(true);
    }

    /// <summary>Closes the loop with the requester when a run ends: approved, rejected, or returned for
    /// changes. A run still in flight sends nothing.</summary>
    private async Task SendOutcomeMailAsync(WorkflowInstance instance, string? reason, CancellationToken ct)
    {
        var outcome = instance.Status switch
        {
            WorkflowStatus.Completed => WorkflowOutcome.Approved,
            WorkflowStatus.Rejected => WorkflowOutcome.Rejected,
            WorkflowStatus.ChangesRequested => WorkflowOutcome.ChangesRequested,
            _ => (WorkflowOutcome?)null,
        };
        if (outcome is not { } o) return;
        await mailRouter.SendResultAsync(instance.Id, o, reason, ct);
    }

    private void CompleteInstance(WorkflowInstance instance, long? eventDocumentId)
    {
        instance.Status = WorkflowStatus.Completed;
        instance.CompletedAt = DateTime.UtcNow;
        instance.CurrentStageId = null;
        instance.CurrentAssigneePositionId = null;
        instance.AddDomainEvent(new WorkflowApprovedEvent(instance.Id, eventDocumentId)
        {
            TriggeredByUserId = currentUser.UserId?.ToString(),
        });
    }

    /// <summary>First index after <paramref name="fromIndex"/> whose stage should open — skipping Conditional
    /// stages whose condition evaluates false. Returns -1 when the run is finished.</summary>
    private static int NextOpenableIndex(List<WorkflowStage> stages, int fromIndex, IReadOnlyDictionary<string, string?> context)
    {
        for (var i = fromIndex + 1; i < stages.Count; i++)
        {
            var s = stages[i];
            if (s.Type == StageType.Conditional && !WorkflowConditionEvaluator.Evaluate(s.ConditionExpression, context))
                continue;   // condition false → skip this stage
            return i;
        }
        return -1;
    }

    /// <summary>Builds the value context a conditional stage is evaluated against: the document's metadata,
    /// its custom-field values, and the last action taken.</summary>
    private async Task<IReadOnlyDictionary<string, string?>> BuildConditionContextAsync(
        WorkflowInstance instance, WorkflowTask lastTask, CancellationToken ct)
    {
        var ctx = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["action"] = lastTask.ActionTaken.ToString(),
        };
        if (instance.EntityType == "Document")
        {
            var doc = await db.Documents.IgnoreQueryFilters().FirstOrDefaultAsync(d => d.Id == instance.EntityId, ct);
            if (doc is not null)
            {
                ctx["Title"] = doc.Title;
                ctx["Status"] = doc.Status.ToString();
                ctx["Confidentiality"] = doc.Confidentiality.ToString();
                ctx["DocumentTypeId"] = doc.DocumentTypeId.ToString();
                var cfs = await db.CustomFieldValues
                    .Where(v => v.EntityType == "Document" && v.EntityId == doc.Id)
                    .Join(db.CustomFieldDefinitions, v => v.FieldId, d => d.Id, (v, d) => new { d.FieldKey, v.Value })
                    .ToListAsync(ct);
                foreach (var cf in cfs) ctx[cf.FieldKey] = cf.Value;
            }
        }
        else if (approvalOutcomes is not null
                 && instance.EntityType == Archiving.Application.Features.Core.IApprovalOutcomeHandler.EntityType)
        {
            // An approval request: its module says what can be tested (e.g. a hire's unit or grade).
            foreach (var (key, value) in await approvalOutcomes.ConditionFieldsAsync(instance.EntityId, ct))
                ctx[key] = value;
        }
        return ctx;
    }

    /// <summary>Maps a stage's assignee configuration to a concrete (position, occupant-user) pair.</summary>
    private async Task<(long? PositionId, long? UserId)> ResolveAssigneeAsync(WorkflowStage stage, CancellationToken ct)
    {
        switch (stage.AssigneeType)
        {
            case StageAssigneeType.Position when stage.AssigneePositionId is { } pid:
                return (pid, await OccupantOfAsync(pid, ct));

            case StageAssigneeType.User when stage.AssigneeUserId is { } uid:
                return (null, uid);

            case StageAssigneeType.OrgUnit when stage.AssigneeOrgUnitId is { } ouId:
                // Route to the unit's manager seat, else any active position in the unit.
                var mgr = await db.OrgUnits.Where(u => u.Id == ouId).Select(u => u.ManagerPositionId).FirstOrDefaultAsync(ct)
                          ?? await db.Positions.Where(p => p.OrgUnitId == ouId && p.IsActive)
                              .OrderByDescending(p => p.Rank).Select(p => (long?)p.Id).FirstOrDefaultAsync(ct);
                return (mgr, mgr is { } m ? await OccupantOfAsync(m, ct) : null);

            case StageAssigneeType.DirectManager when stage.EscalateToPositionId is { } esc:
                return (esc, await OccupantOfAsync(esc, ct));

            default:
                // Role-based or unconfigured: fall back to the explicit position/user if present.
                return (stage.AssigneePositionId,
                        stage.AssigneeUserId ?? (stage.AssigneePositionId is { } p ? await OccupantOfAsync(p, ct) : null));
        }
    }

    private async Task<long?> OccupantOfAsync(long positionId, CancellationToken ct) =>
        await db.Positions.Where(p => p.Id == positionId).Select(p => p.CurrentOccupantUserId ?? p.ActingUserId).FirstOrDefaultAsync(ct);

    private async Task NotifyAsync(long userId, string title, string body, string entityType, long entityId, CancellationToken ct)
    {
        db.Notifications.Add(new Notification
        {
            RecipientUserId = userId,
            Title = title,
            Body = body,
            Type = NotificationType.Task,
            Channels = NotificationChannel.InApp,
            EntityType = entityType,
            EntityId = entityId,
        });
        await Task.CompletedTask;
    }

    private async Task<Result<WorkflowInstanceDto>> LoadInstanceResultAsync(long id, CancellationToken ct)
    {
        var instance = await db.WorkflowInstances
            .Include(i => i.WorkflowDefinition)
            .Include(i => i.Tasks).ThenInclude(t => t.Stage)
            .Include(i => i.CurrentStage)
            .FirstOrDefaultAsync(i => i.Id == id, ct);
        return instance is null
            ? Result<WorkflowInstanceDto>.Fail("نسخة سير العمل غير موجودة")
            : Result<WorkflowInstanceDto>.Ok(ToInstanceDto(instance));
    }

    private static WorkflowDefinitionDto ToDefinitionDto(WorkflowDefinition d, int runCount = 0) => new(
        d.Id, d.Name, d.Description, d.TriggerModule, d.DocumentTypeId, d.MailCategoryId, d.Version, d.IsActive,
        d.Stages.OrderBy(s => s.Order).Select(s => new WorkflowStageDto(
            s.Id, s.Name, s.Order, s.AssigneeType.ToString(), s.AssigneePositionId, s.AssigneeOrgUnitId,
            s.AssigneeUserId, s.ResponseHours, s.EscalateAfterHours, s.EscalateToPositionId,
            s.AllowedActions.ToString(), s.IsFinal,
            s.Type.ToString(), s.ConditionExpression, s.ParallelGroupId, s.RequiresAllParallelComplete,
            s.AssignmentType.ToString(), s.AssignmentExpression, s.RequiresCorrespondence,
            s.RejectBehavior.ToString(), s.ReturnResume.ToString(), s.MinimumApprovals, s.Color, s.IsHrAudit)).ToList(),
        runCount);

    /// <summary>Keeps the column a palette key: anything longer, or with a character no key can
    /// contain, is dropped back to the default tile rather than stored and rendered as nothing.</summary>
    private static string? NormalizeColor(string? color)
    {
        var key = color?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(key) || key.Length > 16) return null;
        return key.All(c => c is >= 'a' and <= 'z') ? key : null;
    }

    private static WorkflowInstanceDto ToInstanceDto(WorkflowInstance i) => new(
        i.Id, i.WorkflowDefinitionId, i.WorkflowDefinition.Name, i.EntityType, i.EntityId,
        i.CurrentStageId, i.CurrentStage?.Name, i.CurrentAssigneePositionId, i.Status.ToString(),
        i.StartedAt, i.DueAt, i.CompletedAt,
        i.Tasks.OrderBy(t => t.Id).Select(t => new WorkflowTaskDto(
            t.Id, t.WorkflowInstanceId, t.StageId, t.Stage.Name, t.AssignedToPositionId, t.AssignedToUserId,
            t.Status.ToString(), t.DueAt, t.ActionTaken.ToString(), t.Note, t.CompletedAt, t.IsEscalated)).ToList());
}
