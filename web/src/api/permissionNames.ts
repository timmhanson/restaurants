/**
 * What a permission is called on the Permissions screens. Most read well as their own name spelled out
 * ("Buy Postage"); one that would not gets its words here.
 */
const NAMES: Record<string, string> = {
  PayOwnBills: 'Own Restaurant’s Payment Method',
  ManageAiAssistant: 'Manage AI Assistant',
  UseAiAssistant: 'Use AI Assistant',
}

export const permissionName = (p: string) => NAMES[p] ?? p.replace(/([A-Z])/g, ' $1').trim()
