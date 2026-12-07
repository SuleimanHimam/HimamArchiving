import { auth } from './auth'

/** Whether the caller may take back a request still with its approvers: whoever submitted it, or the system
 *  administrator. The server decides; this only draws the button. */
export const canWithdraw = (r: { status: string; requesterUserId: number | null }) =>
  r.status === 'Submitted' && (auth.isSystemAdmin() || (r.requesterUserId != null && r.requesterUserId === auth.getUser()?.id))
