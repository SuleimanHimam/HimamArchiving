using System.Text.Json;
using Archiving.Domain.Enums;

namespace Archiving.Application.Features.Workflow;

/// <summary>
/// Structural checks on a route before it is stored. Each one refuses a route the engine could save
/// but never finish: a stage nobody owns, a deadline already past, a quorum the group cannot reach,
/// a return with nowhere to go. The designer runs the same checks to point at the stage at fault;
/// these are the ones that count.
/// </summary>
public static class WorkflowDefinitionRules
{
    public const int MaxNameLength = 200;
    public const int MaxResponseHours = 8760;   // one year

    /// <summary>Operators <c>WorkflowConditionEvaluator</c> understands; anything else would fail open.</summary>
    public static readonly IReadOnlySet<string> ConditionOperators =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "equals", "notEquals", "greaterThan", "lessThan", "contains", "isEmpty" };

    /// <returns>The first problem found, in Arabic for the administrator, or null when the route is sound.</returns>
    public static string? Validate(CreateWorkflowDefinitionRequest r)
    {
        if (string.IsNullOrWhiteSpace(r.Name)) return "اسم المسار مطلوب";
        if (r.Name.Trim().Length > MaxNameLength) return $"اسم المسار أطول من {MaxNameLength} حرفًا";
        if (r.Stages is null || r.Stages.Count == 0) return "يجب تعريف مرحلة واحدة على الأقل";

        var stages = r.Stages.OrderBy(s => s.Order).ToList();

        if (stages.Count(s => s.IsFinal) > 1)
            return "مرحلة نهائية واحدة فقط مسموحة: ينتهي المسار عند أول مرحلة نهائية فلا تُبلغ التي بعدها";

        for (var i = 0; i < stages.Count; i++)
        {
            var s = stages[i];
            var label = string.IsNullOrWhiteSpace(s.Name) ? $"المرحلة {i + 1}" : $"المرحلة «{s.Name.Trim()}»";

            if (string.IsNullOrWhiteSpace(s.Name)) return $"المرحلة {i + 1}: اسم المرحلة مطلوب";
            if (s.ResponseHours < 1 || s.ResponseHours > MaxResponseHours)
                return $"{label}: مهلة الرد يجب أن تكون بين 1 و{MaxResponseHours} ساعة";
            if (s.EscalateAfterHours is { } esc && (esc < 1 || esc > MaxResponseHours))
                return $"{label}: مهلة التصعيد يجب أن تكون بين 1 و{MaxResponseHours} ساعة";

            if (!HasAssignee(s)) return $"{label}: اختر المسؤول عن هذه المرحلة";

            if (i == 0 && s.RejectBehavior == RejectBehavior.ReturnToPreviousStage)
                return $"{label}: هي المرحلة الأولى، فلا توجد مرحلة سابقة يُرجَع إليها عند الرفض";

            if (s.Type == StageType.Parallel)
            {
                if (s.ParallelGroupId is not > 0) return $"{label}: حدّد رقم مجموعة التوازي";
                var groupSize = stages.Count(x => x.Type == StageType.Parallel && x.ParallelGroupId == s.ParallelGroupId);
                if (s.MinimumApprovals is { } q && (q < 1 || q > groupSize))
                    return $"{label}: عدد الاعتمادات المطلوبة ({q}) يجب أن يكون بين 1 و{groupSize} (عدد مراحل المجموعة)";
            }

            if (s.Type == StageType.Conditional && ConditionProblem(s.ConditionExpression) is { } problem)
                return $"{label}: {problem}";
        }
        return null;
    }

    private static bool HasAssignee(CreateWorkflowStageRequest s) => s.AssignmentType switch
    {
        // Resolved at run time from the requester's place in the structure.
        DynamicAssignmentType.DepartmentHead or DynamicAssignmentType.OrgHierarchy
            or DynamicAssignmentType.DocumentOwnerDepartment or DynamicAssignmentType.GeneralDirector => true,
        _ => s.AssigneeType switch
        {
            StageAssigneeType.Position => s.AssigneePositionId is > 0,
            StageAssigneeType.OrgUnit => s.AssigneeOrgUnitId is > 0,
            StageAssigneeType.User => s.AssigneeUserId is > 0,
            // The engine routes DirectManager to EscalateToPositionId; without it nobody receives the task.
            StageAssigneeType.DirectManager => s.EscalateToPositionId is > 0,
            _ => false,
        },
    };

    /// <summary>A conditional stage with no usable condition is evaluated as "always true", i.e. it
    /// silently behaves as sequential. Refused so the administrator sees it.</summary>
    public static string? ConditionProblem(string? expression)
    {
        if (string.IsNullOrWhiteSpace(expression)) return "المرحلة شرطية لكن الشرط فارغ";
        try
        {
            using var doc = JsonDocument.Parse(expression);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return "صيغة الشرط غير صحيحة";
            var field = root.TryGetProperty("field", out var f) && f.ValueKind == JsonValueKind.String ? f.GetString() : null;
            var op = root.TryGetProperty("operator", out var o) && o.ValueKind == JsonValueKind.String ? o.GetString() : null;
            if (string.IsNullOrWhiteSpace(field)) return "اختر الحقل الذي يُفحص في الشرط";
            if (string.IsNullOrWhiteSpace(op) || !ConditionOperators.Contains(op)) return "اختر عملية مقارنة صحيحة في الشرط";
            var needsValue = !op.Equals("isEmpty", StringComparison.OrdinalIgnoreCase);
            if (needsValue && (!root.TryGetProperty("value", out var v) || v.ValueKind is JsonValueKind.Null
                || (v.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(v.GetString()))))
                return "أدخل القيمة التي يُقارن بها الشرط";
            return null;
        }
        catch (JsonException) { return "صيغة الشرط غير صحيحة"; }
    }
}
