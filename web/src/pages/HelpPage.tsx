import { useMemo, useState, type ReactNode } from 'react'
import { Link } from 'react-router-dom'
import { useAuth } from '../auth/AuthContext'
import { useAiOffered } from '../components/AiAssistant'
import { Empty, Spinner } from '../components/ui'
import TrainingVideo from '../components/TrainingVideo'

interface Topic {
  id: string
  title: string
  /** Extra words someone might search for that are not in the title. */
  words: string
  show: boolean
  body: ReactNode
  /** The screens it is about, for the buttons under it. */
  links?: { to: string; label: string }[]
}

/**
 * Help: the two-minute tour, and short answers to "how do I…", for everyone in an investment group. Each person
 * sees the topics for what they are allowed to do, so nothing here points at a screen they cannot open.
 * It says "mailed for you" and "the assistant", like every screen a group reads, and no prices: those are on the
 * screen where they are confirmed.
 */
export default function HelpPage() {
  const { user, has, isAdmin, isGroupWide, isTeamMember, overseeing, contextLoaded } = useAuth()
  // The assistant's page is in the menu only of a group that has the assistant, so its topic is shown only then.
  const aiOffered = useAiOffered(Boolean(user) && !overseeing && isAdmin)
  const [q, setQ] = useState('')
  const [openId, setOpenId] = useState<string | null>(null)

  const canSend = has('ViewComments') && has('MarkResponded')
  const above = user?.role === 'Manager' || isTeamMember ? 'your owner or manager' : 'your investment group’s administrator'

  const topics: Topic[] = useMemo(() => [
    {
      id: 'enter', title: 'Enter a guest’s card', words: 'new comment complaint add type offer coupon address phone duplicate repeat guest save', show: true,
      links: [{ to: '/enter', label: 'Open Enter Card' }],
      body: (
        <>
          <p>Whenever a guest calls, writes, fills in a survey or tells someone at the counter about their visit, it goes in here.</p>
          <ol>
            <li>Choose <strong>how the comment came in</strong>.</li>
            <li>Choose <strong>the offer</strong> on the coupon card. The date it was issued and how long it is good for are filled in for you. Change the signature if someone else signed the card.</li>
            <li>Type the <strong>guest’s name and mailing address</strong>. A phone number or a street address is needed, so a guest who has had a card before can be spotted.</li>
            <li>Pick the <strong>restaurant</strong>, the <strong>visit date</strong> and the <strong>reason</strong>, and type what happened. Internal notes are for your own people and are never printed on the card.</li>
            <li>Press <strong>Save card</strong>.</li>
          </ol>
          <p className="muted small">If the guest already has a card, the site shows what it found before saving, so you can decide whether this is a new card or the same one.</p>
        </>
      ),
    },
    {
      id: 'send', title: 'Send the coupon cards', words: 'print mail mailed for you postcard stamp stamps by hand postage preview not sent red number', show: canSend,
      links: [{ to: '/print', label: 'Open Print Cards' }],
      body: (
        <>
          <p><strong>Print Cards</strong> lists every card that has not gone out yet. The red number beside it in the menu is how many are waiting.</p>
          <ul>
            <li><strong>Mailed for you</strong> (when your investment group has it switched on): both sides of each card are printed and the card is mailed to the guest. There is nothing for you to print. The price for each card is shown before you confirm, and it goes on the group’s monthly bill.</li>
            <li><strong>Stamps by hand</strong>: print the cards onto your own postcards, add a stamp and post them. What a card you print yourself costs is shown on the screen before you print.</li>
          </ul>
          <p>Tick the cards to send, then use the button at the top of the list. Cards are marked as sent once they have gone, and leave the list.</p>
          <p className="muted small">A card needs a full mailing address (street, city, state and zip) to be mailed. One without it stays in All Comments, where you can add the address.</p>
        </>
      ),
    },
    {
      id: 'follow', title: 'Follow up with guests', words: 'reply replied call phone arrived waiting due follow-up usps delivered in the mail note attempt', show: has('ViewComments'),
      links: [{ to: '/follow-up', label: 'Open Follow Up' }],
      body: (
        <>
          <p>A guest is finished with when three things have happened: someone has <strong>replied</strong> to them, their card has been <strong>sent</strong>, and someone has <strong>checked it arrived</strong>.</p>
          <ul>
            <li><strong>Sending a card is not replying.</strong> “Replied” is only ever what a person records after they have actually answered the guest.</li>
            <li><strong>Follow Up</strong> lists who still needs a reply and who is due a call to check their card arrived. Open a guest to record the reply, log a call or add a note.</li>
            <li>For cards mailed for you, the list shows the day the card really went into the mail and what the post office (USPS) last said about it. A card that was returned or sent on elsewhere is shown in red.</li>
            <li>The yellow bar at the top of every screen appears when follow-up calls are due.</li>
          </ul>
        </>
      ),
    },
    {
      id: 'redeem', title: 'When a guest brings their card in', words: 'scan qr code redeem redeemed used coupon genuine check expired phone camera twice', show: true,
      body: (
        <>
          <ol>
            <li>Point a phone’s camera at the <strong>square code</strong> on the card and open the link it shows. Sign in if it asks.</li>
            <li>The screen says whether the card is <strong>genuine</strong>, who it was sent to, what it is good for, and whether it has expired or already been used.</li>
            <li>{has('MarkResponded') ? <>Press <strong>Mark coupon redeemed</strong>. From then on the card shows as already redeemed, so it cannot be used twice.</> : <>You can check a card. Marking it redeemed is done by {above}.</>}</li>
          </ol>
          <p className="muted small">No phone to hand? Find the guest in {has('ViewComments') ? 'Follow Up or All Comments and mark the coupon redeemed there' : 'the record with a manager'}.</p>
        </>
      ),
    },
    {
      id: 'find', title: 'Find or correct a comment', words: 'search all comments edit change fix address wrong remove delete download csv export history', show: has('ViewComments'),
      links: [{ to: '/comments', label: 'Open All Comments' }],
      body: (
        <>
          <p><strong>All Comments</strong> keeps every card for your restaurants. Search by name, phone, address or what was written, and filter by restaurant or date.</p>
          <ul>
            <li>Open a comment to see everything about it: what was entered, each time its card was sent and to which address, replies, calls and notes.</li>
            <li>{has('EditComments') ? 'Correct a name, an address or the details there. Every change is kept in the history.' : `Correcting a comment is done by ${above}.`}</li>
            <li>If a card went to the wrong address, correct the address there and the card can be sent again.</li>
          </ul>
        </>
      ),
    },
    {
      id: 'analytics', title: 'See how your restaurants are doing', words: 'analytics report chart reasons day of week repeat guests redeemed how quickly compare roll-up', show: has('ViewAnalytics'),
      links: [{ to: '/analytics', label: 'Open Analytics' }],
      body: (
        <>
          <p><strong>Analytics</strong> shows what comes up most, where and on which days, how quickly guests are answered, how many are repeat guests, and how many coupons have been used.</p>
          <p>Choose one restaurant or all of yours at the top, and a range of visit dates. With more than one restaurant, the comparison table puts them side by side.</p>
        </>
      ),
    },
    {
      id: 'people', title: 'Add people and restaurants', words: 'staff user manager owner team login email sign in password reset suspend remove restaurant new location', show: isAdmin || has('ManageTeamLogin'),
      links: [...(isAdmin ? [{ to: '/restaurants', label: 'Open Restaurants & Staff' }] : []), { to: '/users', label: 'Open All Staff' }],
      body: (
        <>
          <ul>
            {isAdmin && <li><strong>Restaurants &amp; Staff</strong> has each restaurant’s details and who works there. Add a restaurant, an owner or a manager there.</li>}
            <li><strong>People sign in with their email address.</strong> Adding someone asks for their name, their email and a password to start with; they choose their own the first time they sign in.</li>
            <li>A <strong>team login</strong> is one shared login for the crew at a restaurant. It can only enter cards, and it has a login name instead of an email address.</li>
            <li><strong>All Staff</strong> is where a password is reset, and where someone is suspended or removed.</li>
          </ul>
        </>
      ),
    },
    {
      id: 'design', title: 'Change how the card looks', words: 'card design logo colour color wording picture layout design it for me assistant postcard front back', show: isAdmin && has('DesignCards'),
      links: [{ to: '/card-design', label: 'Open Card Design' }],
      body: (
        <>
          <p><strong>Card Design</strong> is the card guests receive when it is mailed for you: your logo, colours and wording, with a picture of both sides as it will print.</p>
          <ul>
            <li>The group has one card for every restaurant; a restaurant can have its own instead.</li>
            <li><strong>Design it for me</strong> offers three designs from a few words about how the card should feel. Pick one, then change anything you like before saving.</li>
            <li>Cards you print yourself use the layout under Settings, so they can line up with postcards you already have printed.</li>
          </ul>
        </>
      ),
    },
    {
      id: 'settings', title: 'Settings and permissions', words: 'offers reasons sources expiry months signature who can do what owner manager allowed follow-up days timing', show: isGroupWide,
      links: [{ to: '/settings', label: 'Open Settings' }, { to: '/permissions', label: 'Open Permissions' }],
      body: (
        <>
          <ul>
            <li><strong>Settings</strong> holds the choices behind every card: the offers and how long a coupon is good for, the reasons, how comments come in, and how a guest who has had a card before is spotted.</li>
            <li><strong>Permissions</strong> decides what owners and managers may do. A manager can never do more than the owners can.</li>
            <li>Both save each change as you make it and say “Saved.” There is no Save button to forget.</li>
          </ul>
        </>
      ),
    },
    {
      id: 'assistant', title: 'Set up the assistant', words: 'ai assistant process levels reward face switch on off configuration requests usage', show: isAdmin && aiOffered === true,
      links: [{ to: '/assistant', label: 'Open AI Assistant' }],
      body: (
        <>
          <p><strong>AI Assistant</strong>, under Configuration in the menu, holds your investment group’s choices for the assistant on Enter Card.</p>
          <ul>
            <li>Switch it on or off for all restaurants, where that is yours to decide.</li>
            <li>Tick the levels to offer. With one, Enter Card has a single Process button; with several, whoever enters the card chooses each time.</li>
            <li>Choose the reward each face stands for. Whoever enters the card can still pick another.</li>
            <li>The list at the bottom shows every press of Process in a month. What it cost is on your monthly bill, on Billing.</li>
          </ul>
          <p>Each change saves as you make it and says “Saved.”</p>
        </>
      ),
    },
    {
      id: 'billing', title: 'Billing', words: 'bill invoice pay payment method card bank price cost monthly credit free cards each restaurant own account separate split automatic', show: isAdmin,
      links: [{ to: '/billing', label: 'Open Billing' }],
      body: (
        <>
          <p><strong>Billing</strong> shows what the group is billed each month for cards mailed for you and cards you print yourself, any free cards or credit you still have, and how the bill is paid.</p>
          <p>A payment method is added on a secure page of the payment company’s own. Card and bank numbers are never typed into this site or kept by it.</p>
          {(isGroupWide || has('PayOwnBills')) && (
            <p>
              <strong>A restaurant paying its own way.</strong> On Billing, <strong>Who pays each bill</strong> lists your restaurants: press <strong>Add its own</strong> beside
              one to save a bank account or card for it alone. From the next bills it gets a bill of its own, paid with that. A restaurant without one is paid by the
              investment group. Each one has its own automatic payment.{' '}
              {isGroupWide ? 'You can do this for any restaurant, and an owner for their own unless Permissions says otherwise.' : 'You see and pay the bills of the restaurants you have done this for; the rest are your investment group’s.'}
            </p>
          )}
          <p>
            Where a payment method is needed before cards are mailed or the assistant is used, that is asked restaurant by restaurant: a restaurant with one is not
            held back by another that has none. While your investment group has free uses or credit, a restaurant with no payment method can still use them.
          </p>
        </>
      ),
    },
    {
      id: 'password', title: 'Your password and signing in', words: 'password change forgot forgotten reset sign in login email code locked out', show: true,
      links: isTeamMember ? undefined : [{ to: '/password', label: 'Open Password' }],
      body: isTeamMember ? (
        <p>This is a shared team login. Its password is set and changed by {above}; ask them if it stops working.</p>
      ) : (
        <>
          <ul>
            <li>You sign in with your <strong>email address</strong>.</li>
            <li>To change your password, press <strong>Password</strong> at the top right, then type your current password and a new one.</li>
            <li>If you have forgotten it, choose <strong>Forgot your password?</strong> on the sign-in screen. A 6-digit code is emailed to you. If the email does not come, {above} can set a new password for you.</li>
          </ul>
        </>
      ),
    },
    {
      id: 'missing', title: 'Something is missing, or I am stuck', words: 'cannot see not allowed permission missing menu button greyed help contact support wrong', show: true,
      body: (
        <>
          <ul>
            <li><strong>What you see is what you have been allowed.</strong> If a screen or a button described here is not in your menu, it has not been given to you{isGroupWide ? ' or it is switched off for your group' : ''}.</li>
            <li>{isGroupWide ? 'As an administrator you decide what owners and managers may do, under Permissions.' : `Ask ${above}: they can give you what you need, reset a password, or correct something for you.`}</li>
            <li>Nothing is lost by looking around. Sending cards and anything that costs money always asks you to confirm first.</li>
          </ul>
        </>
      ),
    },
  // Permissions change who sees what; `has` is a new function each render, so the user object stands for them.
  // eslint-disable-next-line react-hooks/exhaustive-deps
  ], [user, has, isAdmin, isGroupWide, isTeamMember, canSend, above, aiOffered])

  if (!contextLoaded) return <Spinner />

  const mine = topics.filter((t) => t.show)
  const words = q.toLowerCase().split(/\s+/).filter(Boolean)
  const found = words.length === 0 ? mine : mine.filter((t) => words.every((w) => `${t.title} ${t.words}`.toLowerCase().includes(w)))

  return (
    <div className="help" style={{ maxWidth: 1040 }}>
      <div className="page-head">
        <h1>Help</h1>
      </div>

      <div className="help-top">
        <TrainingVideo where="Help" />
        <div className="panel">
          <h2>How it works, in two minutes</h2>
          <p>The tour follows one guest from their comment to their card: entering it, sending it, following up, and welcoming them back.</p>
          <ul className="help-quick">
            <li><strong>1. Enter Card</strong>: type in what the guest said and what you are offering.</li>
            <li><strong>2. Send it</strong>: mailed for you, or printed here with a stamp.</li>
            <li><strong>3. Follow up</strong>: reply, and check the card arrived.</li>
            <li><strong>4. Welcome them back</strong>: scan the card and mark it used.</li>
          </ul>
        </div>
      </div>

      {overseeing ? (
        // A System Administrator's own area has no restaurant screens, so the how-to topics would lead nowhere.
        <div className="panel" style={{ marginTop: '1rem' }}>
          <h2>What your investment groups see</h2>
          <p>
            Every group is asked to play this tour on its welcome screen, and finds it again here under Help, with short answers on entering cards, sending them, following up,
            redeeming a coupon, people, card design, billing and passwords. Each person sees the topics for what they are allowed to do.
          </p>
          <p className="muted" style={{ marginBottom: 0 }}>
            To read Help as a group reads it, open a group with Impersonate on <Link to="/groups">Investment Groups</Link>.
          </p>
        </div>
      ) : (
      <>
      <h2 className="section-head">How do I…</h2>
      <div className="panel help-search">
        <label className="field" style={{ margin: 0 }}>
          <span>Search help</span>
          <input type="search" value={q} onChange={(e) => setQ(e.target.value)} placeholder="For example: print, password, redeem" />
        </label>
      </div>
      {found.length === 0 ? (
        <Empty>Nothing in Help matches “{q}”. Try one word, such as “print” or “password”.</Empty>
      ) : (
        <div className="help-topics">
          {found.map((t) => (
            <details key={t.id} className="help-topic" open={openId === t.id || (words.length > 0 && found.length === 1)} onToggle={(e) => { const isOpen = (e.currentTarget as HTMLDetailsElement).open; setOpenId((cur) => (isOpen ? t.id : cur === t.id ? null : cur)) }}>
              <summary>{t.title}</summary>
              <div className="help-topic-body">
                {t.body}
                {t.links && t.links.length > 0 && (
                  <div className="row-actions">
                    {t.links.map((l) => <Link key={l.to} className="btn btn-sm" to={l.to}>{l.label}</Link>)}
                  </div>
                )}
              </div>
            </details>
          ))}
        </div>
      )}
      </>
      )}
    </div>
  )
}
