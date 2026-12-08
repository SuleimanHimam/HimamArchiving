import { useMemo, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import type { AxiosError } from 'axios'
import { Eye, Plus, Power, Trash2, Users } from 'lucide-react'
import {
  workflow, ASSIGNEE_TYPE, ASSIGNMENT_TYPE, REJECT_BEHAVIOR, RETURN_RESUME, STAGE_TYPE, WF_ACTION,
  APPROVAL_CONDITION_FIELDS, CONDITION_FIELDS, CONDITION_OPERATORS, parseCondition, serializeCondition,
  type ConditionOperator, type CreateStageRequest, type WorkflowDefinitionListItem, type WorkflowStageDto,
} from '../../lib/workflow'
import { diwan } from '../../lib/diwan'
import { organization } from '../../lib/organization'
import { documents } from '../../lib/documents'
import { LabeledInput, LabeledSelect, LabeledTextarea } from '../../components/ui/labeled-input'
import { Card, CardContent, CardHeader } from '../../components/ui/card'
import WorkflowCanvas, {
  STAGE_COLORS, stageColor, type CanvasStage, type CanvasMenuActions, type StageColor,
} from '../../components/workflow/WorkflowCanvas'
import { useToast } from '../../components/toast'
import { useConfirmDialog } from '../../components/ui/confirm-dialog'
import { auth } from '../../lib/auth'
import ConditionValueField from './ConditionValueField'
import '../../styles/workflow.css'
import '../../styles/forms.css'

/* مصمّم سير العمل — the administrator draws a route here and the engine runs it. No workflow is
   written in code: a new kind of request is a new route on this canvas, bound to a تصنيف البريد,
   and composing internal mail under that classification starts it. */

type StageDraft = CreateStageRequest & { key: string }


const ACTION_CHOICES: { value: number; label: string }[] = [
  { value: WF_ACTION.Approve, label: 'اعتماد' },
  { value: WF_ACTION.Reject, label: 'رفض' },
  { value: WF_ACTION.RequestChanges, label: 'إعادة للتعديل' },
  { value: WF_ACTION.Return, label: 'إرجاع لمرحلة سابقة' },
  { value: WF_ACTION.Comment, label: 'تعليق' },
  { value: WF_ACTION.Close, label: 'إغلاق' },
]

const DEFAULT_ACTIONS = WF_ACTION.Approve | WF_ACTION.Reject | WF_ACTION.RequestChanges | WF_ACTION.Comment

let seq = 0
function newStage(order: number): StageDraft {
  seq += 1
  return {
    key: `s${seq}`,
    name: '',
    order,
    assigneeType: ASSIGNEE_TYPE.Position,
    assignmentType: ASSIGNMENT_TYPE.Static,
    responseHours: 48,
    allowedActions: DEFAULT_ACTIONS,
    isFinal: false,
    rejectBehavior: REJECT_BEHAVIOR.StopAndReturnToRequester,
    returnResume: RETURN_RESUME.ResumeAtSameStage,
    type: STAGE_TYPE.Sequential,
    // No colour of its own: the canvas paints it by kind (sequential, committee, conditional), so the
    // colours say something. The administrator can still pick one per stage.
    color: null,
  }
}

/** Select value for routes that decide approval requests (HR actions and other modules), which have no
 *  mail category: the module starts the run itself when a request is submitted. */
const APPROVAL_TRIGGER = 'approval'

/** The server's own reason when it gives one (it validates every save), else the generic line. */
const errorOf = (e: unknown, fallback: string) =>
  (e as AxiosError<{ error?: string }>).response?.data?.error ?? fallback

const enumOf = (map: Record<string, number>, name: string | null | undefined, fallback: number) =>
  (name != null && map[name] !== undefined ? map[name] : fallback)

/** AllowedActions arrives as flag names ("Approve, Reject") or, from some queries, as the number. */
function actionFlags(value: string): number {
  if (/^\d+$/.test(value.trim())) return Number(value)
  return value.split(',').reduce((acc, n) => acc | ((WF_ACTION as Record<string, number>)[n.trim()] ?? 0), 0)
}

/** A stored stage back into the editable draft the designer works on. */
function toDraft(s: WorkflowStageDto): StageDraft {
  seq += 1
  return {
    key: `s${seq}`,
    name: s.name,
    order: s.order,
    // "Role" exists only on seeded routes: the engine never resolves it, so the stage reaches nobody.
    // Shown as an unchosen seat, which the save then asks the administrator to pick.
    assigneeType: s.assigneeType === 'Role' ? ASSIGNEE_TYPE.Position
      : enumOf(ASSIGNEE_TYPE, s.assigneeType, ASSIGNEE_TYPE.Position),
    assigneePositionId: s.assigneePositionId,
    assigneeOrgUnitId: s.assigneeOrgUnitId,
    assigneeUserId: s.assigneeUserId,
    responseHours: s.responseHours,
    escalateAfterHours: s.escalateAfterHours,
    escalateToPositionId: s.escalateToPositionId,
    allowedActions: actionFlags(s.allowedActions),
    isFinal: s.isFinal,
    type: enumOf(STAGE_TYPE, s.type, STAGE_TYPE.Sequential),
    conditionExpression: s.conditionExpression,
    parallelGroupId: s.parallelGroupId,
    requiresAllParallelComplete: s.requiresAllParallelComplete,
    assignmentType: enumOf(ASSIGNMENT_TYPE, s.assignmentType, ASSIGNMENT_TYPE.Static),
    assignmentExpression: s.assignmentExpression,
    rejectBehavior: enumOf(REJECT_BEHAVIOR, s.rejectBehavior, REJECT_BEHAVIOR.StopAndReturnToRequester),
    returnResume: enumOf(RETURN_RESUME, s.returnResume, RETURN_RESUME.ResumeAtSameStage),
    minimumApprovals: s.minimumApprovals,
    color: s.color,
    isHrAudit: s.isHrAudit,
  }
}

const hasAssignee = (s: StageDraft) => {
  if ((s.assignmentType ?? ASSIGNMENT_TYPE.Static) !== ASSIGNMENT_TYPE.Static) return true
  switch (s.assigneeType) {
    case ASSIGNEE_TYPE.Position: return !!s.assigneePositionId
    case ASSIGNEE_TYPE.OrgUnit: return !!s.assigneeOrgUnitId
    case ASSIGNEE_TYPE.User: return !!s.assigneeUserId
    case ASSIGNEE_TYPE.DirectManager: return !!s.escalateToPositionId
    default: return false
  }
}

const groupSize = (stages: StageDraft[], s: StageDraft) =>
  stages.filter((x) => x.type === STAGE_TYPE.Parallel && x.parallelGroupId === s.parallelGroupId).length

/** The designer's copy of the server's save rules (WorkflowDefinitionRules) for one stage, so the
 *  administrator is taken to the stage at fault. The server checks again; its answer is the one that counts. */
function stageProblem(s: StageDraft, i: number, stages: StageDraft[], t: (k: string, o?: Record<string, unknown>) => string)
  : string | null {
  const name = s.name.trim()
  if (!name) return t('wfd.err.stageName')
  if (!hasAssignee(s)) return t('wfd.err.assignee', { name })
  if (!(s.responseHours >= 1 && s.responseHours <= 8760)) return t('wfd.err.hours', { name })
  if (i === 0 && s.rejectBehavior === REJECT_BEHAVIOR.ReturnToPreviousStage) return t('wfd.err.firstReturn')
  if (s.type === STAGE_TYPE.Parallel) {
    if (!s.parallelGroupId || s.parallelGroupId < 1) return t('wfd.err.group', { name })
    const size = groupSize(stages, s)
    if (s.minimumApprovals != null && (s.minimumApprovals < 1 || s.minimumApprovals > size))
      return t('wfd.err.quorum', { name, size })
  }
  if (s.type === STAGE_TYPE.Conditional) {
    const c = parseCondition(s.conditionExpression)
    if (!c.field.trim() || !c.operator || (c.operator !== 'isEmpty' && !c.value.trim()))
      return t('wfd.err.condition', { name })
  }
  return null
}

function firstProblem(stages: StageDraft[], t: (k: string, o?: Record<string, unknown>) => string)
  : { key?: string; message: string } | null {
  if (stages.filter((s) => s.isFinal).length > 1) return { message: t('wfd.err.finals') }
  for (const [i, s] of stages.entries()) {
    const message = stageProblem(s, i, stages, t)
    if (message) return { key: s.key, message }
  }
  return null
}

/** The route being looked at, when it came from "Defined paths" rather than a blank canvas. */
interface OpenRoute { id: number; name: string; version: number; runCount: number }

export default function WorkflowDesignerPage() {
  const { t } = useTranslation()
  const toast = useToast()
  const { confirm } = useConfirmDialog()
  const qc = useQueryClient()

  const { data: defs } = useQuery({ queryKey: ['workflow', 'definitions'], queryFn: workflow.definitions })
  const { data: categories } = useQuery({
    queryKey: ['diwan', 'categories', 'internal'],
    queryFn: () => diwan.categories(),
  })
  const { data: positions } = useQuery({ queryKey: ['org', 'positions'], queryFn: () => organization.positions() })
  const { data: orgUnits } = useQuery({ queryKey: ['org', 'units'], queryFn: () => documents.orgUnits() })
  const { data: users } = useQuery({ queryKey: ['org', 'users'], queryFn: () => documents.users() })

  const [name, setName] = useState('')
  const [description, setDescription] = useState('')
  const [categoryId, setCategoryId] = useState('')
  const [stages, setStages] = useState<StageDraft[]>(() => [newStage(1)])
  const [selected, setSelected] = useState<string | null>(null)
  const [saving, setSaving] = useState(false)
  const [open, setOpen] = useState<OpenRoute | null>(null)
  // A route requests have already run on is shown, not edited: its stages are their history.
  const locked = (open?.runCount ?? 0) > 0
  // Paths are institution-wide: only the System Administrator (Workflow.Edit) changes them. Everyone
  // else who can open the designer sees the paths read-only; the server refuses their writes anyway.
  const canEdit = auth.hasPermission('Workflow.Edit')
  const readOnly = locked || !canEdit

  // Binding a route to an outgoing-only classification would build a trigger that can never fire.
  const usableCategories = useMemo(
    () => (categories ?? []).filter((c) => c.isActive && c.scope !== 'External'),
    [categories],
  )
  const isApproval = categoryId === APPROVAL_TRIGGER
  const triggerLabel = isApproval
    ? t('workflowApproval.triggerLabel')
    : usableCategories.find((c) => String(c.id) === categoryId)?.name ?? ''

  const patch = (key: string, next: Partial<StageDraft>) =>
    setStages((list) => list.map((s) => (s.key === key ? { ...s, ...next } : s)))

  const insertAfter = (afterKey: string | null) =>
    setStages((list) => {
      const at = afterKey === null ? list.length : list.findIndex((s) => s.key === afterKey) + 1
      const stage = newStage(at + 1)
      const next = [...list.slice(0, at), stage, ...list.slice(at)]
      setSelected(stage.key)
      return next.map((s, i) => ({ ...s, order: i + 1 }))
    })

  const removeStage = async (key: string) => {
    if (stages.length <= 1) { toast.error(t('wfd.lastStage')); return }
    const target = stages.find((s) => s.key === key)
    if (!target) return
    if (!(await confirm({
      message: t('wfd.confirmDeleteStage', { name: target.name.trim() || t('wfd.unnamedStage') }),
      destructive: true,
    }))) return
    setSelected(null)
    setStages((list) => list.filter((s) => s.key !== key).map((s, i) => ({ ...s, order: i + 1 })))
  }

  const insertBefore = (beforeKey: string) =>
    setStages((list) => {
      const at = Math.max(0, list.findIndex((s) => s.key === beforeKey))
      const stage = newStage(at + 1)
      const next = [...list.slice(0, at), stage, ...list.slice(at)]
      setSelected(stage.key)
      return next.map((s, i) => ({ ...s, order: i + 1 }))
    })

  /** A copy of a configured stage, dropped in right after it — the quickest way to build the
   *  second of two near-identical approvals without walking the whole form again. */
  const duplicate = (key: string) =>
    setStages((list) => {
      const at = list.findIndex((s) => s.key === key)
      if (at < 0) return list
      const copy: StageDraft = { ...list[at], key: `s${seq += 1}`, name: `${list[at].name} (نسخة)` }
      const next = [...list.slice(0, at + 1), copy, ...list.slice(at + 1)]
      setSelected(copy.key)
      return next.map((s, i) => ({ ...s, order: i + 1 }))
    })

  /** Drag-and-drop from the canvas: pull the dragged stage out and drop it where the target sits. */
  const reorder = (fromKey: string, toKey: string) =>
    setStages((list) => {
      const from = list.findIndex((s) => s.key === fromKey)
      const to = list.findIndex((s) => s.key === toKey)
      if (from < 0 || to < 0 || from === to) return list
      const next = [...list]
      const [moved] = next.splice(from, 1)
      next.splice(to, 0, moved)
      return next.map((s, i) => ({ ...s, order: i + 1 }))
    })

  const move = (key: string, delta: number) =>
    setStages((list) => {
      const i = list.findIndex((s) => s.key === key)
      const j = i + delta
      if (i < 0 || j < 0 || j >= list.length) return list
      const next = [...list]
      ;[next[i], next[j]] = [next[j], next[i]]
      return next.map((s, k) => ({ ...s, order: k + 1 }))
    })

  /** Everything the canvas's right-click menu can change, in one object. The menu edits the same
   *  draft the settings panel does, so a change made either way shows in both immediately. */
  const canvasMenu: CanvasMenuActions = {
    insertBefore,
    duplicate,
    move,
    setColor: (key: string, color: StageColor) => patch(key, { color }),
    setType: (key: string, type: number) => setStages((list) => list.map((s) => (s.key === key
      // Same rule as the settings panel: the type decides which routing field means anything, so
      // switching clears the one that no longer applies.
      ? {
        ...s,
        type,
        parallelGroupId: type === STAGE_TYPE.Parallel ? (s.parallelGroupId ?? 1) : null,
        conditionExpression: type === STAGE_TYPE.Conditional ? s.conditionExpression : null,
        minimumApprovals: type === STAGE_TYPE.Parallel ? s.minimumApprovals : null,
      }
      : s))),
    setFinal: (key: string, isFinal: boolean) => patch(key, { isFinal }),
  }

  const toggleAction = (key: string, bit: number, on: boolean) =>
    setStages((list) => list.map((s) => (s.key === key
      ? { ...s, allowedActions: on ? s.allowedActions | bit : s.allowedActions & ~bit }
      : s)))

  /** The stage list as the canvas needs it, with assignees resolved to names. */
  /** A stage's condition in words for the canvas ("أثر الحركة = تعيين"), values named from the
   *  lists the condition builder already loaded. */
  const conditionText = (expression: string | null | undefined): string | null => {
    const c = parseCondition(expression)
    if (!c.field.trim() || !c.operator) return null
    const field = t(`wfd.cond.fields.${c.field.trim()}`, { defaultValue: c.field.trim() })
    const op = t(`wfd.cond.ops.${c.operator}`)
    if (c.operator === 'isEmpty') return `${field} ${op}`
    const byId = (key: readonly unknown[]) =>
      qc.getQueryData<{ id: number; name: string }[]>(key)?.find((x) => String(x.id) === c.value)
    const value = (() => {
      switch (c.field.trim()) {
        case 'hr.effect': return t(`hr.effect.${c.value}`, { defaultValue: c.value })
        case 'hr.category': return t(`hr.category.${c.value}`, { defaultValue: c.value })
        case 'action': return t(`wfd.cond.actions.${c.value}`, { defaultValue: c.value })
        case 'hr.orgUnitId': return byId(['hr', 'orgUnits'])?.name ?? orgUnits?.find((u) => String(u.id) === c.value)?.name
        case 'hr.siteId': return byId(['hr', 'sites'])?.name
        case 'hr.gradeId': return byId(['hr', 'lookups', 'grade'])?.name
        case 'hr.appointmentTypeId': return byId(['hr', 'lookups', 'appointment_type'])?.name
        case 'hr.actionType':
          return (qc.getQueryData<{ code: string; name: string }[]>(['hr', 'actionTypes', 'all']) ?? [])
            .find((x) => x.code.toLowerCase() === c.value.toLowerCase())?.name
        default: return undefined
      }
    })() ?? c.value
    return `${field} ${op} ${value}`
  }

  const canvasStages: CanvasStage[] = useMemo(() => stages.map((s, i) => ({
    key: s.key,
    name: s.name,
    assignmentType: s.assignmentType,
    assigneeType: s.assigneeType,
    parallelGroupId: s.parallelGroupId,
    minimumApprovals: s.minimumApprovals,
    conditionExpression: s.conditionExpression,
    isFinal: s.isFinal,
    color: s.color,
    type: s.type,
    requiresAll: s.requiresAllParallelComplete ?? false,
    conditionLabel: s.type === STAGE_TYPE.Conditional ? conditionText(s.conditionExpression) : null,
    problem: stageProblem(s, i, stages, t),
    assigneeName:
      (s.assignmentType ?? 0) !== ASSIGNMENT_TYPE.Static ? null
        : s.assigneeType === ASSIGNEE_TYPE.Position
          ? positions?.find((p) => p.id === s.assigneePositionId)?.title ?? null
          : s.assigneeType === ASSIGNEE_TYPE.OrgUnit
            ? orgUnits?.find((u) => u.id === s.assigneeOrgUnitId)?.name ?? null
            : s.assigneeType === ASSIGNEE_TYPE.User
              ? users?.find((u) => u.id === s.assigneeUserId)?.fullName ?? null
              : null,
  })), [stages, positions, orgUnits, users, t]) // eslint-disable-line react-hooks/exhaustive-deps -- conditionText reads the query cache

  const current = stages.find((s) => s.key === selected) ?? null
  const currentIndex = stages.findIndex((s) => s.key === selected)

  function startNew() {
    setOpen(null)
    setName(''); setDescription(''); setCategoryId('')
    setStages([newStage(1)]); setSelected(null)
  }

  /** "Defined paths" → the designer: the stored route drawn on the canvas, ready to check or fix. */
  async function openRoute(id: number) {
    try {
      const d = await workflow.definition(id)
      setOpen({ id: d.id, name: d.name, version: d.version, runCount: d.runCount })
      setName(d.name)
      setDescription(d.description ?? '')
      setCategoryId(d.triggerModule === 'InternalMail' && d.mailCategoryId != null ? String(d.mailCategoryId) : APPROVAL_TRIGGER)
      const drafts = d.stages.map(toDraft)
      setStages(drafts.length ? drafts : [newStage(1)])
      setSelected(drafts[0]?.key ?? null)
      // The shell scrolls its own main pane, not the window.
      document.querySelector('.page__head')?.scrollIntoView({ behavior: 'smooth', block: 'start' })
    } catch (e) {
      toast.error(errorOf(e, t('wfd.actionFailed')))
    }
  }

  async function toggleActive(d: WorkflowDefinitionListItem) {
    try {
      await workflow.setDefinitionActive(d.id, !d.isActive)
      toast.success(d.isActive ? t('wfd.deactivated') : t('wfd.activated'))
      qc.invalidateQueries({ queryKey: ['workflow', 'definitions'] })
    } catch (e) {
      toast.error(errorOf(e, t('wfd.actionFailed')))
    }
  }

  async function deleteRoute(d: WorkflowDefinitionListItem) {
    if (!(await confirm({ message: t('wfd.confirmDelete', { name: d.name }), destructive: true }))) return
    try {
      await workflow.deleteDefinition(d.id)
      toast.success(t('wfd.deleted'))
      if (open?.id === d.id) startNew()
      qc.invalidateQueries({ queryKey: ['workflow', 'definitions'] })
    } catch (e) {
      toast.error(errorOf(e, t('wfd.actionFailed')))
    }
  }

  async function save() {
    if (readOnly) return
    if (!name.trim()) { toast.error('اسم سير العمل مطلوب.'); return }
    if (!categoryId) { toast.error('اختر تصنيف البريد الذي يُشغّل سير العمل.'); return }
    if (!stages.length) { toast.error('أضف مرحلة واحدة على الأقل.'); return }
    const taken = defs?.some((d) => d.id !== open?.id && d.name.trim() === name.trim())
    if (taken) { toast.error(t('wfd.err.duplicateName')); return }
    const problem = firstProblem(stages, t)
    if (problem) {
      if (problem.key) setSelected(problem.key)
      toast.error(problem.message)
      return
    }
    if (!stages.some((s) => s.isFinal)) {
      if (!(await confirm({
        message: 'لم تُعلَّم أي مرحلة كنهائية. سينتهي سير العمل بعد آخر مرحلة. المتابعة؟',
      }))) return
    }

    setSaving(true)
    try {
      const body = {
        name: name.trim(),
        description: description.trim() || null,
        triggerModule: isApproval ? 'ApprovalRequest' : 'InternalMail',
        mailCategoryId: isApproval ? null : Number(categoryId),
        isActive: true,
        // The draft key is a UI concern for React reconciliation; the API takes the stage as configured.
        stages: stages.map((s) => {
          const rest: Partial<StageDraft> = { ...s }
          delete rest.key
          return rest as CreateStageRequest
        }),
      }
      if (open) {
        await workflow.updateDefinition(open.id, body)
        toast.success(t('wfd.updated'))
      } else {
        await workflow.createDefinition(body)
        toast.success(isApproval ? t('workflowApproval.saved') : 'حُفظ المسار، وسيبدأ تلقائيًا مع أول مراسلة بهذا التصنيف.')
      }
      startNew()
      qc.invalidateQueries({ queryKey: ['workflow', 'definitions'] })
    } catch (e) {
      toast.error(errorOf(e, t('wfd.saveFailed')))
    } finally {
      setSaving(false)
    }
  }

  const triggerName = (d: WorkflowDefinitionListItem) =>
    d.triggerModule === 'InternalMail' ? t('wfd.triggerMail') : t('wfd.triggerApproval')

  return (
    <div>
      <header className="page__head">
        <div>
          <h1>مصمّم سير العمل</h1>
          <p className="muted">
            ارسم المسار هنا وينفّذه النظام تلقائيًا عبر المراسلات — لا يحوّل أحد المعاملة يدويًا.
          </p>
        </div>
        <div className="page__headactions">
          {open && canEdit && (
            <button type="button" className="btn btn-ghost" onClick={startNew}>
              <Plus size={14} aria-hidden /> {t('wfd.newButton')}
            </button>
          )}
          {canEdit && (
            <button type="button" className="btn btn-primary" disabled={saving || locked} onClick={save}>
              {open ? t('wfd.saveChanges') : 'حفظ المسار'}
            </button>
          )}
        </div>
      </header>

      <Card>
        <CardHeader>
          <h2 className="wfd__h2">
            {!open ? t('wfd.newRoute')
              : t(readOnly ? 'wfd.viewRoute' : 'wfd.editRoute', { name: open.name, version: open.version })}
          </h2>
        </CardHeader>
        <CardContent>
          {!canEdit && <p className="wfd__locked" role="status">{t('wfd.viewOnly')}</p>}
          {canEdit && locked && <p className="wfd__locked" role="status">{t('wfd.locked', { count: open?.runCount ?? 0 })}</p>}
          <fieldset className="wfd__lockset" disabled={readOnly}>
          <div className="wfd__grid">
            <LabeledInput label="اسم سير العمل" value={name} required
              onChange={(e) => setName(e.target.value)} />
            <LabeledSelect label={t('workflowApproval.triggerField')} value={categoryId} required
              onChange={(e) => setCategoryId(e.target.value)}
              hint={isApproval ? t('workflowApproval.hint') : 'الشرط: بريد داخلي جديد + هذا التصنيف ⇒ يبدأ المسار.'}>
              <option value="">— اختر —</option>
              {/* Two kinds of start: a module submitting a request, or internal mail sent under a
                  classification. Grouped so "Payslip" reads as a mail classification, not as payroll. */}
              <optgroup label={t('wfd.groupSystem')}>
                <option value={APPROVAL_TRIGGER}>{t('workflowApproval.option')}</option>
              </optgroup>
              {usableCategories.length > 0 && (
                <optgroup label={t('wfd.groupMail')}>
                  {usableCategories.map((c) => (
                    <option key={c.id} value={c.id}>{t('wfd.mailOption', { name: c.name })}</option>
                  ))}
                </optgroup>
              )}
            </LabeledSelect>
            <LabeledTextarea label="وصف" rows={1} value={description}
              onChange={(e) => setDescription(e.target.value)} />
          </div>
          </fieldset>

          <div className="wfd__canvaswrap">
            <WorkflowCanvas
              stages={canvasStages}
              triggerLabel={triggerLabel}
              triggerTitle={isApproval ? t('workflowApproval.triggerTitle') : undefined}
              selectedKey={selected}
              onSelect={setSelected}
              onInsertAfter={readOnly
                ? () => toast.error(canEdit ? t('wfd.locked', { count: open?.runCount ?? 0 }) : t('wfd.viewOnly'))
                : insertAfter}
              onReorder={readOnly ? undefined : reorder}
              onDelete={readOnly ? undefined : removeStage}
              menu={readOnly ? undefined : canvasMenu}
            />
          </div>

          {!current ? (
            <p className="wfd__empty">اختر مرحلة من المخطّط لتحرير إعداداتها.</p>
          ) : (
            <fieldset className="wfd__lockset" disabled={readOnly}>
            <section className="wfd__stage">
              <div className="wfd__panelhead">
                <span className="wfd__num">{currentIndex + 1}</span>
                <h3>إعدادات المرحلة</h3>
                <span style={{ marginInlineStart: 'auto', display: 'flex', gap: '.4rem' }}>
                  <button type="button" className="btn btn-ghost btn-sm" title="تقديمها في الترتيب"
                    disabled={currentIndex === 0} onClick={() => move(current.key, -1)}>▲</button>
                  <button type="button" className="btn btn-ghost btn-sm" title="تأخيرها في الترتيب"
                    disabled={currentIndex === stages.length - 1} onClick={() => move(current.key, 1)}>▼</button>
                  <button type="button" className="btn btn-seal btn-sm" title="حذف المرحلة"
                    onClick={() => removeStage(current.key)}>
                    <Trash2 size={14} aria-hidden />
                  </button>
                </span>
              </div>

              {/* Colour first: it is what the administrator will look for on the canvas before
                  reading a single label, and it costs one click. */}
              <div className="wfd__swatches" role="radiogroup" aria-label="لون المرحلة">
                <span className="wfd__swatches__label">لون المرحلة</span>
                {/* "Auto" paints the stage by its kind, which is what makes the canvas readable. */}
                <button type="button" role="radio" aria-checked={current.color == null}
                  className={`wfd__swatch wfd__swatch--auto ${current.color == null ? 'is-on' : ''}`}
                  title={t('wfc.autoColor')} onClick={() => patch(current.key, { color: null })}>
                  {t('wfc.auto')}
                </button>
                {(Object.keys(STAGE_COLORS) as (keyof typeof STAGE_COLORS)[]).map((k) => {
                  const on = current.color === k
                  const c = stageColor(k)
                  return (
                    <button
                      key={k}
                      type="button"
                      role="radio"
                      aria-checked={on}
                      className={`wfd__swatch ${on ? 'is-on' : ''}`}
                      style={{ background: c.bg, color: c.fg, borderColor: c.accent }}
                      title={STAGE_COLORS[k].label}
                      onClick={() => patch(current.key, { color: k })}
                    >
                      {on ? '●' : ''}
                    </button>
                  )
                })}
              </div>

              <div className="wfd__grid">
                <LabeledInput label="اسم المرحلة" value={current.name} required
                  onChange={(e) => patch(current.key, { name: e.target.value })} />

                <LabeledSelect label="نوع المرحلة" value={String(current.type ?? STAGE_TYPE.Sequential)}
                  onChange={(e) => {
                    const type = Number(e.target.value)
                    // The type decides which routing field means anything, so switching clears the
                    // other one — a stage left with both a group and a condition reads as two
                    // different kinds of step at once.
                    patch(current.key, {
                      type,
                      parallelGroupId: type === STAGE_TYPE.Parallel ? (current.parallelGroupId ?? 1) : null,
                      conditionExpression: type === STAGE_TYPE.Conditional ? current.conditionExpression : null,
                      minimumApprovals: type === STAGE_TYPE.Parallel ? current.minimumApprovals : null,
                    })
                  }}
                  hint="تسلسلية: تبدأ بعد سابقتها · متوازية: مع مراحل مجموعتها · شرطية: تُتخطّى إن لم يتحقق شرطها.">
                  <option value={STAGE_TYPE.Sequential}>تسلسلية</option>
                  <option value={STAGE_TYPE.Parallel}>متوازية</option>
                  <option value={STAGE_TYPE.Conditional}>شرطية</option>
                </LabeledSelect>

                <LabeledSelect label="المسؤول" value={String(current.assignmentType ?? 0)}
                  onChange={(e) => patch(current.key, { assignmentType: Number(e.target.value) })}
                  hint={t((current.assignmentType ?? 0) === ASSIGNMENT_TYPE.DepartmentHead ? 'wfd.assignHint.deptHead'
                    : (current.assignmentType ?? 0) === ASSIGNMENT_TYPE.OrgHierarchy ? 'wfd.assignHint.hierarchy'
                      : (current.assignmentType ?? 0) === ASSIGNMENT_TYPE.GeneralDirector ? 'wfd.assignHint.generalDirector'
                      : 'wfd.assignHint.static')}>
                  <option value={ASSIGNMENT_TYPE.Static}>محدَّد (وظيفة/إدارة/شخص)</option>
                  <option value={ASSIGNMENT_TYPE.DepartmentHead}>مدير إدارة مُقدّم الطلب</option>
                  <option value={ASSIGNMENT_TYPE.OrgHierarchy}>المستوى الأعلى في الهيكل</option>
                  <option value={ASSIGNMENT_TYPE.GeneralDirector}>{t('wfd.assign.generalDirector')}</option>
                </LabeledSelect>

                {(current.assignmentType ?? 0) === ASSIGNMENT_TYPE.Static && (
                  <LabeledSelect label="نوع الجهة" value={String(current.assigneeType)}
                    onChange={(e) => patch(current.key, {
                      assigneeType: Number(e.target.value),
                      assigneePositionId: null, assigneeOrgUnitId: null, assigneeUserId: null,
                    })}>
                    <option value={ASSIGNEE_TYPE.Position}>وظيفة (المقعد)</option>
                    <option value={ASSIGNEE_TYPE.OrgUnit}>إدارة</option>
                    <option value={ASSIGNEE_TYPE.User}>شخص بعينه</option>
                    {/* "Direct manager" is not offered for new stages: the engine resolves it only from
                        an escalation seat this screen never sets, so it duplicated "مدير إدارة مُقدّم
                        الطلب" while sending the task nowhere. Kept visible on a route that already has it. */}
                    {current.assigneeType === ASSIGNEE_TYPE.DirectManager && (
                      <option value={ASSIGNEE_TYPE.DirectManager}>المدير المباشر</option>
                    )}
                  </LabeledSelect>
                )}

                {(current.assignmentType ?? 0) === ASSIGNMENT_TYPE.Static
                  && current.assigneeType === ASSIGNEE_TYPE.Position && (
                  <LabeledSelect label="الوظيفة" value={String(current.assigneePositionId ?? '')}
                    onChange={(e) => patch(current.key, { assigneePositionId: Number(e.target.value) || null })}>
                    <option value="">— اختر —</option>
                    {(positions ?? []).map((p) => (
                      <option key={p.id} value={p.id}>{p.title} — {p.orgUnitName}</option>
                    ))}
                  </LabeledSelect>
                )}

                {(current.assignmentType ?? 0) === ASSIGNMENT_TYPE.Static
                  && current.assigneeType === ASSIGNEE_TYPE.OrgUnit && (
                  <LabeledSelect label="الإدارة" value={String(current.assigneeOrgUnitId ?? '')}
                    onChange={(e) => patch(current.key, { assigneeOrgUnitId: Number(e.target.value) || null })}>
                    <option value="">— اختر —</option>
                    {(orgUnits ?? []).map((u) => <option key={u.id} value={u.id}>{u.name}</option>)}
                  </LabeledSelect>
                )}

                {(current.assignmentType ?? 0) === ASSIGNMENT_TYPE.Static
                  && current.assigneeType === ASSIGNEE_TYPE.User && (
                  <LabeledSelect label="الموظف" value={String(current.assigneeUserId ?? '')}
                    onChange={(e) => patch(current.key, { assigneeUserId: Number(e.target.value) || null })}>
                    <option value="">— اختر —</option>
                    {(users ?? []).map((u) => <option key={u.id} value={u.id}>{u.fullName}</option>)}
                  </LabeledSelect>
                )}

                {/* Kept as typed (no silent fallback to 24): a wrong value is pointed out on save. */}
                <LabeledInput label="مهلة الرد (ساعات)" type="number" min={1} max={8760} step={1}
                  value={current.responseHours ? String(current.responseHours) : ''}
                  onChange={(e) => patch(current.key, { responseHours: Math.trunc(Number(e.target.value)) || 0 })} />

                <LabeledSelect label="عند الرفض" value={String(current.rejectBehavior ?? 0)}
                  onChange={(e) => patch(current.key, { rejectBehavior: Number(e.target.value) })}
                  hint={currentIndex === 0 ? t('wfd.firstStageReject') : t('wfd.rejectHint')}>
                  <option value={REJECT_BEHAVIOR.StopAndReturnToRequester}>
                    إيقاف المسار وإبلاغ مُقدّم الطلب بالسبب
                  </option>
                  {/* Nothing precedes the first stage. Still listed if a moved stage carries it, so
                      the save can name the problem instead of the value vanishing. */}
                  {(currentIndex > 0 || current.rejectBehavior === REJECT_BEHAVIOR.ReturnToPreviousStage) && (
                    <option value={REJECT_BEHAVIOR.ReturnToPreviousStage}>الإرجاع إلى المرحلة السابقة</option>
                  )}
                </LabeledSelect>

                <LabeledSelect label="بعد التعديل يستأنف من" value={String(current.returnResume ?? 0)}
                  onChange={(e) => patch(current.key, { returnResume: Number(e.target.value) })}>
                  <option value={RETURN_RESUME.ResumeAtSameStage}>هذه المرحلة (تبقى الاعتمادات السابقة)</option>
                  <option value={RETURN_RESUME.RestartFromStart}>البداية</option>
                </LabeledSelect>

                {/* Shown only where the stage's own type gives them meaning. */}
                {(current.type ?? STAGE_TYPE.Sequential) === STAGE_TYPE.Parallel && (
                  <LabeledInput label="مجموعة التوازي" type="number" min={1}
                    value={String(current.parallelGroupId ?? '')}
                    onChange={(e) => patch(current.key, { parallelGroupId: Number(e.target.value) || null })}
                    hint="المراحل المتجاورة التي تحمل نفس الرقم تُرسَل معًا وتظهر متفرّعة في المخطّط." />
                )}

                {(current.type ?? STAGE_TYPE.Sequential) === STAGE_TYPE.Parallel && (
                  <LabeledInput label={t('wfd.quorumLabel')} type="number" min={1}
                    max={groupSize(stages, current)}
                    value={String(current.minimumApprovals ?? '')}
                    onChange={(e) => patch(current.key, { minimumApprovals: Number(e.target.value) || null })}
                    hint={t('wfd.quorumHint', { size: groupSize(stages, current) })} />
                )}
              </div>

              {(current.type ?? STAGE_TYPE.Sequential) === STAGE_TYPE.Conditional && (() => {
                // Field / comparison / value picked from lists, stored as the JSON the engine reads.
                const c = parseCondition(current.conditionExpression)
                // An approval path tests the request (e.g. a hire's unit); a mail path, the document.
                const fields: readonly string[] = isApproval ? APPROVAL_CONDITION_FIELDS : CONDITION_FIELDS
                const known = fields.includes(c.field)
                const custom = c.field !== '' && !known
                const set = (next: Partial<typeof c>) =>
                  patch(current.key, { conditionExpression: serializeCondition({ ...c, ...next }) })
                return (
                  <div className="wfd__grid wfd__cond">
                    <LabeledSelect label={t('wfd.cond.field')} required
                      value={custom ? '__custom' : c.field}
                      onChange={(e) => set({ field: e.target.value === '__custom' ? ' ' : e.target.value, value: '' })}
                      hint={t(isApproval ? 'wfd.cond.hintApproval' : 'wfd.cond.hint')}>
                      <option value="">{t('wfd.cond.pick')}</option>
                      {fields.map((f) => <option key={f} value={f}>{t(`wfd.cond.fields.${f}`)}</option>)}
                      <option value="__custom">{t('wfd.cond.custom')}</option>
                    </LabeledSelect>
                    {custom && (
                      <LabeledInput label={t('wfd.cond.customKey')} required dir="ltr"
                        value={c.field.trim()}
                        onChange={(e) => set({ field: e.target.value.replace(/\s/g, '') || ' ' })} />
                    )}
                    <LabeledSelect label={t('wfd.cond.operator')} required value={c.operator}
                      onChange={(e) => set({ operator: e.target.value as ConditionOperator })}>
                      <option value="">— اختر —</option>
                      {CONDITION_OPERATORS.map((o) => <option key={o} value={o}>{t(`wfd.cond.ops.${o}`)}</option>)}
                    </LabeledSelect>
                    {c.operator !== 'isEmpty' && (
                      <ConditionValueField field={c.field.trim()} value={c.value} onChange={(value) => set({ value })} />
                    )}
                  </div>
                )
              })()}

              <fieldset className="wfd__actions">
                <legend>الإجراءات المتاحة في هذه المرحلة</legend>
                {ACTION_CHOICES.map((a) => (
                  <label key={a.value} className="wfd__check">
                    <input type="checkbox" checked={(current.allowedActions & a.value) !== 0}
                      onChange={(e) => toggleAction(current.key, a.value, e.target.checked)} />
                    {a.label}
                  </label>
                ))}
                <label className="wfd__check wfd__check--final">
                  <input type="checkbox" checked={current.isFinal}
                    onChange={(e) => patch(current.key, { isFinal: e.target.checked })} />
                  مرحلة نهائية (ينتهي المسار عندها)
                </label>
                {isApproval && (
                  <label className="wfd__check" title={t('wfd.hrAuditHint')}>
                    <input type="checkbox" checked={current.isHrAudit ?? false}
                      onChange={(e) => patch(current.key, { isHrAudit: e.target.checked })} />
                    {t('wfd.hrAudit')}
                  </label>
                )}
              </fieldset>
            </section>
            </fieldset>
          )}

          <div className="wfd__foot">
            <span className="wfd__hint">
              <Users size={14} aria-hidden />
              تنتهي كل مسارات المراسلات بإعادة النتيجة تلقائيًا إلى مُقدّم الطلب.
            </span>
            {canEdit && (
              <button type="button" className="btn btn-primary" disabled={saving || locked} onClick={save}>
                {open ? t('wfd.saveChanges') : 'حفظ المسار'}
              </button>
            )}
          </div>
        </CardContent>
      </Card>

      <Card className="wfd__list">
        <CardHeader><h2 className="wfd__h2">المسارات المعرّفة</h2></CardHeader>
        <CardContent>
          {!defs?.length
            ? <p className="muted">لا توجد مسارات بعد.</p>
            : (
              <table className="wfd__table">
                <thead>
                  <tr>
                    <th>الاسم</th><th>المُشغِّل</th><th>تصنيف البريد</th>
                    <th>المراحل</th><th>الإصدار</th><th>{t('wfd.runs')}</th><th>الحالة</th>
                    <th>{t('wfd.actions')}</th>
                  </tr>
                </thead>
                <tbody>
                  {defs.map((d: WorkflowDefinitionListItem) => (
                    <tr key={d.id} className={`wfd__row ${open?.id === d.id ? 'is-open' : ''}`}
                      onClick={() => openRoute(d.id)}>
                      <td>
                        <button type="button" className="wfd__link" onClick={(e) => { e.stopPropagation(); openRoute(d.id) }}>
                          {d.name}
                        </button>
                      </td>
                      <td><span className="badge">{triggerName(d)}</span></td>
                      <td>{d.mailCategoryName ?? '—'}</td>
                      <td className="wf-step">{d.stageCount}</td>
                      <td className="wf-step">{d.version}</td>
                      <td className="wf-step">{d.runCount}</td>
                      <td>
                        <span className={`badge ${d.isActive ? 'public' : 'internal'}`}>
                          {d.isActive ? 'مفعّل' : 'موقوف'}
                        </span>
                      </td>
                      <td className="wfd__rowactions" onClick={(e) => e.stopPropagation()}>
                        <button type="button" className="btn btn-ghost btn-sm" title={t('wfd.open')}
                          aria-label={t('wfd.open')} onClick={() => openRoute(d.id)}>
                          <Eye size={14} aria-hidden />
                        </button>
                        {canEdit && (
                          <>
                            <button type="button" className="btn btn-ghost btn-sm"
                              title={d.isActive ? t('wfd.deactivate') : t('wfd.activate')}
                              aria-label={d.isActive ? t('wfd.deactivate') : t('wfd.activate')}
                              onClick={() => toggleActive(d)}>
                              <Power size={14} aria-hidden />
                            </button>
                            <button type="button" className="btn btn-seal btn-sm" title={t('wfd.delete')}
                              aria-label={t('wfd.delete')} disabled={d.runCount > 0} onClick={() => deleteRoute(d)}>
                              <Trash2 size={14} aria-hidden />
                            </button>
                          </>
                        )}
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            )}
        </CardContent>
      </Card>
    </div>
  )
}
