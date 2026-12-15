import { Link } from 'react-router-dom'
import { AiGroupPanel } from '../components/AiAssistant'

/**
 * Configuration, "AI Assistant": the group's own choices for the assistant on Enter Card (on or off where that is
 * the group's to decide, the levels offered, the reward each face stands for) and how it is being used. What it has
 * cost is on the monthly bill, on Billing.
 */
export default function AssistantPage() {
  return (
    <>
      <h1>AI Assistant</h1>
      <p className="muted">
        How the assistant on Enter Card is set up for your investment group, and how it is being used. What it costs goes on your monthly bill, which is on{' '}
        <Link to="/billing">Billing</Link>.
      </p>
      <AiGroupPanel />
    </>
  )
}
