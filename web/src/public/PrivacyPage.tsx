import { Link } from 'react-router-dom'
import { COMPANY, PRODUCT } from '../components/Brand'
import PublicLayout, { PageHead, usePublicSite } from './PublicLayout'

/** What the site keeps, why, who else handles it and how to have it corrected or removed. Written to be read. */
export default function PrivacyPage() {
  const site = usePublicSite()
  const email = site?.contactEmail ?? 'sales@granarysoftware.com'
  const mail = <a href={`mailto:${email}`}>{email}</a>
  return (
    <PublicLayout title="Privacy">
      <PageHead kicker="Privacy" title="What we keep, and why.">
        {PRODUCT} is run by {COMPANY}. This page says in plain words what information the site holds, what it is used for and what it is never used for.
      </PageHead>
      <section className="mk-section" style={{ paddingTop: '3.5rem' }}>
        <div className="mk-wrap mk-prose">
          <p style={{ marginTop: 0, color: 'var(--mk-muted)' }}>Last updated November 29, 2026.</p>

          <h2>The short version</h2>
          <ul>
            <li>Restaurants use {PRODUCT} to send a coupon card to a guest they want to welcome back. The site keeps what is needed to do that and to follow up.</li>
            <li>Guests’ information is never sold, rented or used for advertising.</li>
            <li>It is shared only with the services that print and mail the card, check the address, take payment and send email, and only as far as each needs.</li>
            <li>You can ask us at any time to correct or remove information: {mail}.</li>
          </ul>

          <h2>Who this page is for</h2>
          <p>
            Three kinds of people: <strong>visitors</strong> to this public site, <strong>customers</strong> (the restaurant groups that have an account, and the owners, managers and team members they add), and
            <strong> guests</strong> of those restaurants, whose details a restaurant enters in order to send them a card.
          </p>

          <h2>What the site keeps</h2>
          <p><strong>About guests</strong>, entered by the restaurant: name, mailing address, phone number and email address where given, the date of the visit, what went wrong, the reward offered, and what became of the card (sent, in the mail, followed up, redeemed). The restaurant decides what to enter; the site asks for no more than is needed to send a card and recognise a returning guest.</p>
          <p><strong>About customers</strong>: names, usernames and email addresses of the people with a login, the restaurants’ names and addresses, the settings they choose and their bills. Passwords are stored only as a one-way hash, which cannot be turned back into the password.</p>
          <p><strong>About payment</strong>: card and bank account numbers never reach this site. They are entered on our payment processor’s own page (Stripe), and the site keeps only Stripe’s reference and a label such as “Visa ending 4242”.</p>
          <p><strong>About use of the site</strong>: a record of what each signed-in person did and when (which page, which button, from which internet address and browser), kept so that mistakes can be traced and misuse noticed. What is typed into a field is not part of that record.</p>
          <p><strong>About visitors</strong>: if you send the Contact form or start creating an account, what you typed there and the internet address it came from. This public site sets no advertising or tracking cookies; it uses your browser’s own storage only to keep you signed in.</p>

          <h2>What it is used for</h2>
          <ul>
            <li>Printing and mailing the coupon card the restaurant asked for, and showing the restaurant where it stands.</li>
            <li>Helping the restaurant follow up, spot a returning guest, and see what goes wrong most often.</li>
            <li>Billing the restaurant group for the cards sent.</li>
            <li>Keeping the site secure and working, and answering people who write to us.</li>
          </ul>
          <p>It is not used to market to guests, and it is not combined with information from anywhere else.</p>

          <h2>Who else handles it</h2>
          <p>We use a small number of outside services, and each is given only what it needs for its part:</p>
          <ul>
            <li>A printing and mailing service receives the card’s contents and the guest’s name and mailing address, and hands the card to the postal service.</li>
            <li>An address verification service receives a mailing address to check it.</li>
            <li>Stripe handles payments from restaurant groups. Guests are never charged anything.</li>
            <li>An email service sends verification codes, bills and messages from the site.</li>
            <li>When a restaurant has switched on the assistant, the notes its staff type about a visit are sent to an AI service to fill in the card and draft a reply. It is off unless the restaurant group chooses it.</li>
            <li>The site and its backups are hosted on Microsoft Azure in the United States.</li>
          </ul>
          <p>We may also disclose information when the law requires it.</p>

          <h2>Who can see it</h2>
          <p>A guest’s details are seen by the people at the restaurant group that entered them, according to the permissions that group has set, and by the small team that runs the site when needed to keep it working or to help that customer. One restaurant group never sees another’s guests.</p>

          <h2>How long it is kept</h2>
          <p>A restaurant group’s information is kept while it has an account, because a returning guest and a redeemed card can only be recognised from the record. Backups are kept for a limited time and then deleted. When a group closes its account, or asks us to remove a guest, we remove the information from the live site and it ages out of the backups.</p>

          <h2>Your choices</h2>
          <ul>
            <li><strong>Guests:</strong> to see, correct or remove what a restaurant holds about you, ask the restaurant that sent your card, or write to us at {mail} and we will pass it on and see that it is done.</li>
            <li><strong>Customers:</strong> you can correct most information yourself in the site. To close an account or have information exported or removed, write to {mail}.</li>
          </ul>

          <h2>Keeping it safe</h2>
          <p>Every connection to the site is encrypted. Keys for outside services are stored encrypted. Access is by named login with permissions handed down by each group, the things people do are recorded, and backups are taken throughout the day. No system is perfectly secure; if something goes wrong that affects your information, we will tell you.</p>

          <h2>Children</h2>
          <p>The site is for restaurants and the people who work in them. It is not meant for children, and we do not knowingly collect information from them.</p>

          <h2>Changes, and how to reach us</h2>
          <p>
            When this page changes, the date at the top changes with it. Questions about any of it: {mail}, or the <Link to="/contact">Contact</Link> page.
          </p>
        </div>
      </section>
    </PublicLayout>
  )
}
