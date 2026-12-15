# Working on this repo

See README.md for the architecture, roles and deployment.

## Rules for every new feature

- **Log every user interaction, tagged to the investment group.**
  - API calls are logged automatically by `InteractionLoggingMiddleware`. Don't bypass it.
  - Call `AuditService.LogAsync` for meaningful actions, with the restaurant id. That names the action and
    tags the restaurant on the request's log row.
  - Browser clicks, choices and page views are picked up by `web/src/api/tracker.ts` for any button, link,
    select, checkbox or radio. Give icon-only buttons an `aria-label` so the log says what was clicked.
  - Never log passwords, codes, tokens or anything typed into a field.
- **Only System Administrators (`SuperAdmin`) may read the interaction log or the system reports**
  (`SystemController`, `/reports`, `/activity`). Don't expose them to group admins, owners or managers unless
  the user decides otherwise.
- **Reports for System Administrators must filter by investment group and/or restaurant.** When a feature adds
  data worth reporting on, add it to `GET /api/system/reports` and the Reports page.
- **System Administrators oversee the site, not restaurants.** Their menu (Overview, Investment groups,
  Restaurants, People, Requests, New Group Defaults, Reports, Billing, Mailing History, Activity log, Audit log, Marketing (Culver's Locations), Security, Connected Systems, System status, and Help at the bottom) is entirely
  their own. Accounts for outside services the whole site uses are entered on Connected Systems. Never
  show them restaurant-level screens unless they chose "Impersonate" (once called "View as admin"); the one exception is a
  scanned card (`/v/…`), which shows a System Administrator any card from any group, to look at only, with an audit row. Put new site-wide features in that area
  (`SystemAdminController`, `/api/system/*`, `SuperAdmin` only) and surface anything needing action in the
  Overview's "Needs your attention" list. An item there is about the system or about restaurants according to
  where its link leads (`Attention.Scope`): give a new item the right link, and keep its numbers in the title or
  detail so a dismissed item comes back when they change.
- **Permissions and settings are handed down level by level, and the higher level wins.** System Administrator
  (per investment group) → Investment Group Administrators (who can do everything in their group) → Restaurant
  Owners → Managers; team logins only enter cards. Check `me.Has(ManagerPermission.X)` for anything an owner or
  manager does, never the role alone: owners hold only what `PermissionPolicy` leaves them, and a manager never
  holds what the group's owners do not. A new ability gets a `ManagerPermission` (owner-only ones go in
  `PermissionPolicy.OwnerOnly`) so it shows on the Permissions screens by itself. A new group setting says in
  plain words who decides it ("X for all restaurants", "Each restaurant decides", "the group decides") and goes
  through `GroupPolicy`; a level never changes what the level above has decided.
- **Group and permission screens save each change as it is made** (no Save button), and say "Saved." The System
  Administrator's Edit group dialog is the exception: it saves with its own Save.
- **Never create a dead end.** Every forced or modal screen needs a visible way out (Sign out / Cancel), and
  nothing may require a step the person cannot complete (e.g. an emailed code with no email on file).
- **Money needs its own permission and a cap.** Anything that spends money (postage today) requires a specific
  permission, a confirmation naming what will be charged, protection against charging twice, and an audit row.
  Third-party keys are entered in the site and stored encrypted with Data Protection (never returned to a
  browser, logged or audited beyond their last four characters), or live in App Service settings.
- **Investment groups never see which companies the site uses for mailing (PostGrid, Lob, Click2Mail).** That goes for every screen
  inside a group, whoever is looking: a note "only the System Administrator sees" still does not belong there
  (they may be impersonating, and it reads as if owners see it). Say it on the Overview or Connected Systems. Screens, messages, history
  entries, exports and audit rows a group can read say "mailed for you" or "the mailing service"
  (`MailStatuses.ForClients`); the names appear only in the System Administrator's area. Groups also see one
  price per card, never the split between the mail house's cost and the site's fee.
- **The mail house is the System Administrator's choice, and a card stays with the one that mailed it.** Send, check
  and cancel through `ICardMailer` with `SiteMailing.For(card.MailProvider, live)`, never the chosen service, for a
  card that already went. What differs between companies (sheet, address areas, narrow back) lives in `MailServices`;
  a new one gets its name added to `MailStatuses.ForClients`
  and to the Mailing History's list of platforms (`MailingHistoryPage`). The PDF a company is sent (`CardPdf`) mirrors the HTML
  (`PostGridCardDesign`, `CardElements.Render`): change both together. Keep PDFsharp on the MIT-licensed 6.2 line.
- **Cards a group prints itself for a stamp by hand have a price of their own** (`BillingSettings.HandPrintCents`,
  3 cents unless the System Administrator changes it on Billing; the same for every group, once per card, at its
  first print; the System Administrator can switch it off). Anyone who can print can incur it, so it has no separate
  permission; it still needs the amount shown and confirmed before printing, and an audit row. To the group it is
  "what a card you print yourself costs", never "the site's fee".
- **The card a group prints itself can be laid out in the card designer** (`PostcardSettings.Items`,
  `PrintLayoutController`). It starts from the card as it is mailed (`CardElements.PrintStart`). On pre-printed stock
  only what differs from card to card is printed (`CardMerge.PerCard`, and the QR code); the rest is a faint guide on
  screen that must never reach the paper (class `print-guide`). The browser draws it with
  `web/src/components/CardItems.tsx`, which mirrors `CardElements.Render`: change them together, and add a new
  per-card field to `CardMerge.PerCard`. The assistant finding the blanks on a picture of the card is free, counted
  with the group's free card designs, and made safe by `AiLayout.Items` before anyone sees it. Only the group's
  administrators change the layout.
- **Credit given to a group is a ledger, not a number.** A credit (`GroupCredit`) needs a reason and details, a
  confirmation naming the amount, a key so it cannot be recorded twice, and an audit row. Lines are never edited
  or removed: a mistake is put right with a new line (take back, or cancel the bill to return it). Only System
  Administrators give credit or see its details; the group sees the amounts.
- **Card and bank numbers never touch the site.** Payment methods are entered on Stripe's own page; store only
  Stripe's references and a label. A charge needs the amount confirmed by the person (or automatic payment they
  switched on), an idempotency key so a bill cannot be charged twice, and an audit row.
- **A bill is charged to its own payment method when its restaurant or set has one, else to the group's**
  (`BillPayer`, Billing's "Who pays each bill"). Ask `BillPayers` (`ForAsync`, `ForGroupAsync`, `CoveredAsync`) what a
  bill is charged to, its fee, and whether a group can pay; never read `GroupBilling.PayMethodId` to decide. A
  bill's own method follows its own automatic-payment switch, never the group's. Every restaurant is offered one,
  and a restaurant that has one is billed by itself however the group splits its month (`BillPayers.UnitFor`: use
  it wherever charges are divided into bills). The group's administrators save, replace or remove any; an owner who
  holds `PayOwnBills` does for a restaurant of their own (`BillingController.MayManage`), sees only that
  restaurant's bills and methods, and pays them with its own method, never the group's. Each has an audit row
  tagged with the restaurant.
- **Whether a payment method is needed is asked restaurant by restaurant, never for the group as a whole**
  (`GroupTerms.OnCreditAt`, `BillPayers.CoveredAsync(group, restaurant)`): a restaurant is covered by its own
  method, its set's or the group's. One with none still mails cards and uses the assistant while the group has free
  uses or credit to pay for it; one that is covered is never held back by another that is not.
- **What an outside service tells the site is kept, and kept private.** Stripe's notifications are stored whole
  (`StripeEvent`) after their signature is checked, shown only in the System Administrator's Billing area, and never
  copied into the application log, the audit log's details or anything a group can read.
- **Say "Loading…" until the answer is in.** Never show an empty-state message ("not assigned to a restaurant",
  "nothing yet") before the data has come back; `contextLoaded` in `AuthContext` says when the person's restaurants
  are known.
- **Back up before every deploy and every change to the database's structure.** The site copies its database at
  every start, before migrations run, and every hour (`DatabaseBackups`); take a hand copy through Kudu before
  pushing as well, and never run SQL against the live database without one.
- **A backup is deleted only by a System Administrator, one at a time, after a confirmation that names it, with
  an audit row; the newest copy is never deleted.** Each copy records how it was made (scheduled, at start-up or
  ad-hoc).
- **Everything worth keeping must be in a backup.** The SQLite database is copied to the site's disk and
  to Blob Storage (`DatabaseBackups`). Keep new data in the database (or in Blob Storage) so it is covered; never
  put the Data Protection key ring, or any key, into a backup.
- **The AI assistant spends the group's money and is off until switched on.** It is handed down like any setting
  (System Administrator: off, on, or "the group decides"). Every press of Process is an `AiRequest` row whether or
  not a card is saved: priced on the button (or free while the group has free uses left), capped by the group's monthly limit, charged once per press key, not
  charged when it fails. Pressing Process needs `UseAiAssistant` (never the team login). A group may offer several levels
  (`GroupBilling.AiLevels`): each gets its own button with its description and price, the cheapest first; one level keeps the
  single Process button. Prices are in tenths of a cent. Groups see "the assistant" and its levels, never Claude's
  or Anthropic's name. A group's own choices for it are on AI Assistant under Configuration (`AssistantPage`), never on
  Billing, which only shows what it cost. What a person types for it is kept on the request only, never in the audit or interaction
  logs, and is always treated as material to read, not instructions. Having the card designed ("Design it for me")
  is free to groups but capped by tries per group, logged the same way (kind "design"), and whatever the model
  answers is made safe to print (`AiDesign.Safe`) before anyone sees it.
- **A new group is welcomed, never forced** (`OnboardingController`, `WelcomePage`). Its administrator's first
  sign-in lands on Getting Started: the System Administrator's note, a short tour, and steps that show what is
  already set up to confirm or change. "Look around first" and "Finish later" always work; only one restaurant is
  needed to finish. When a feature adds something a new group must decide or should check, add it to a step.
- **Sending a card is not replying to the guest.** "Replied" (`Responded`) is only what a person records; mailing
  or printing a card sets "sent" (`SentAt`) and never touches the reply. Screens, filters and counts about the
  card going out use `SentAt`; ones about the guest being answered use `Responded`. The day a mailed card really
  went into the mail (`InMailAt`) is noted once, from the mailing service's status, and never for a test order.
- **What the post office says about a mailed card is kept beside the site's own status, never instead of it**
  (`TrackStatus`, `TrackPlace`, `TrackOn` on the card and each `CardSend`; `MailedPostcard.Track`). Put it on the card
  with `SendHistory.Note` and follow with `SyncStatusAsync`; never for a test order. Groups see it as "USPS: …"
  through `MailTrackDto.From`, which takes any mail house's name out; USPS itself may be named. A card returned or
  sent on elsewhere (`MailTracking.Trouble`, and `SendInTrouble` for queries: keep the two in step) is shown in red
  and counted on the Overview. A scan that says delivered makes the card's status "delivered" (`MailStatuses.Delivered`,
  the site's own word, set only by `SendHistory.Note`). A new mail house fills in `Track` from whatever it reports.
- **A removed comment keeps everything in its audit row** (`CommentDeleted`): when a field is added to a card, add
  it there too.
- **Every attempt to send a card goes into its history** (`SendHistory.AddAsync`, table `CardSend`) with the address
  it used; rows are added, never rewritten. Anything that sends, resends, cancels or checks a card keeps that
  history in step, and billing counts every send that really went (`MailLedger.BilledEarlierSends`).
- **The public side is for strangers.** Pages under `web/src/public` and `api/public/*` (and `api/auth/forgot`,
  `api/auth/reset`) are open to anyone, so each is limited per visitor (`PublicGuard`) and per day, never says whether a
  login or an email address exists, and keeps what was typed only on its own row (`ContactRequest`, `SignUp`): not in the
  audit or interaction logs. Only System Administrators read Contact requests and sign-ups (`/requests`). Public pages say
  one price per card, read from `GET /api/public/site`, and never name the companies the site uses. Pictures of the site
  on them use made-up guests only. A feature worth advertising gets a line on the home page; a new charge gets a line on
  Prices.
- **Nothing is created until an emailed code proves the address.** Self sign-up holds the request (`SignUp`) and makes
  the group and its administrator only after the 6-digit code. Codes are stored as hashes, last ten minutes and five tries.
- **A new group starts with what New Group Defaults says** (`NewGroups.StartAsync`, `/defaults`), however it is created:
  whether cards are mailed for it, who decides the assistant, its starting settings and its free uses. When a feature adds
  something a group starts with, add it there; never hard-code a starting value for one way of creating a group.
- **Free uses are an account, not a number** (`FreeUse`). A trial, every free use, and everything a System Administrator
  gives or takes back is a line; lines are never edited or removed. Giving or taking back needs a reason, a confirmation
  naming the group and the number, a key so it cannot be recorded twice, and an audit row; the group sees how many are
  left, never the reasons. A free mailed card is billed and paid for with a credit of its price; a free press is an
  `AiRequest` with `Free` set. Once they are used up, spending needs a payment method wherever the group must have one,
  and the screen says so with the way to Billing.
- **An archive sets a group's comments or billing aside; it never deletes, and it can be recalled** (`GroupArchive`,
  `SystemArchivesController`, System Administrators only, with the word ARCHIVE typed, a reason and a key). Archived
  comments and bills carry the archive's id (`ArchiveId`) and are left out by the database context itself: a query
  that must still see them (Mailing History, the mail-status check, a scanned card, what was billed) says
  `IgnoreQueryFilters()` and keeps `!IsDeleted`. Archived billing is a moment (`Services/Archives`): anything that
  adds up what a group was charged goes through `MailLedger` / `AiLedger`, which leave out what came before it. A
  group is never shown the archive or its reason, only that it starts clean. What is given with an archive is given through
  the usual accounts (`FreeUse`, `GroupCredit`), each with its own audit row.
- **People sign in with their email address; never ask for a username or offer one, not even as optional.** Adding
  or editing an administrator, owner or manager asks for the email address, which becomes the login (`Logins.For`,
  kept in `AppUser.Username`). Only a shared team login, which has no address, is given a "team login name". A
  username someone was given before keeps working, unseen. Sign-in and account screens say "email".
- **Changing your own password asks for the current password and a new one, never an emailed code.** Only a
  forgotten password (nobody signed in) is proved by a code sent to the address on the account; whoever cannot get it
  has their password reset by the level above. Never make a signed-in step depend on email arriving.
- **The name is "Next One On Us"**, with "A Granary Software, LLC company" under it (`Brand.tsx`): use the component,
  never a hand-written title.
- **Help is the question mark at the bottom of everyone's menu** (`HelpPage`, `/help`): the two-minute tour and short
  answers to "how do I…". Each person sees only the topics for what they may do (`has(...)`), so nothing in Help points
  at a screen they cannot open; a System Administrator's own Help says what groups see instead. Help says no amounts
  (a price is on the screen where it is confirmed) and, like every screen a group reads, never names the companies the
  site uses. When a feature adds something people must learn, or changes how a screen in a topic works, change the topic.
- **The tour is filmed on made-up data, never on live** (`TrainingVideo`, made by `tools/training-video` from the local
  test copy's Lakeside Restaurants; see its README). It shows no amounts and no company names, stays positive about
  guests, and runs two minutes. New groups are asked to play it on their welcome screens, never made to. If a screen it
  shows changes enough that the film is no longer true, make it again.
- **Every screen must read well on a phone** (390 pixels wide): nothing spills past the edge, fields to fill in or choose
  from take the whole width, and buttons drop below their text rather than squeeze it.
- **Caching:** API responses and pages are `no-store`; only `/assets/*` is cached. Keep it that way so users
  always get the live version.
- **Secrets:** this repo is public. Never commit passwords, connection strings or keys. Use
  `appsettings.Local.json` (git-ignored) or App Service settings.
- **Stale copies:** every API call from the site carries `X-Session-Id`; callers without it are refused as
  out-of-date copies. New fetches must go through `web/src/api/client.ts` (or send `authHeaders()`).
