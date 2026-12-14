import { useCallback, useEffect, useState, type FormEvent } from 'react'
import { api } from '../api/client'
import type { Permission, PermissionInfo, RestaurantDto, Role, UserDto, UserRequest } from '../api/types'
import { signsInWith } from '../api/logins'
import { useAuth } from '../auth/AuthContext'
import { ROLE_HELP, roleTitle } from '../auth/roles'
import { Alert, Badge, Confirm, Empty, Field, Modal, RoleBadge, Spinner, fmtDateTime } from '../components/ui'

const groupWideRole = (r: Role) => r === 'SuperAdmin' || r === 'GroupAdmin'

export default function UsersPage() {
  const { user: me, isAdmin, isSuperAdmin, isGroupWide, groupId, has } = useAuth()
  const [users, setUsers] = useState<UserDto[] | null>(null)
  const [restaurants, setRestaurants] = useState<RestaurantDto[]>([])
  const [catalog, setCatalog] = useState<PermissionInfo[]>([])
  // Whether this person chooses what each manager may do: administrators always, owners when their group allows it.
  const [canSetPermissions, setCanSetPermissions] = useState(false)
  const [mapping, setMapping] = useState<UserDto | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [notice, setNotice] = useState<string | null>(null)
  const [editing, setEditing] = useState<UserDto | 'new' | null>(null)
  const [resetting, setResetting] = useState<UserDto | null>(null)
  const [removing, setRemoving] = useState<UserDto | null>(null)
  const [suspending, setSuspending] = useState<UserDto | null>(null)
  const [busy, setBusy] = useState(false)

  const load = useCallback(async () => {
    try {
      const [u, r, p] = await Promise.all([
        api.get<UserDto[]>('/users'),
        api.get<RestaurantDto[]>(isAdmin ? '/restaurants?all=true' : '/restaurants'),
        api.get<{ permissions: PermissionInfo[]; canSet: boolean }>('/users/permissions'),
      ])
      setUsers(u)
      setRestaurants(r)
      setCatalog(p.permissions)
      setCanSetPermissions(p.canSet)
    } catch (e) {
      setError((e as Error).message)
      setUsers([])
    }
  }, [isAdmin])

  useEffect(() => {
    void load()
  }, [load, groupId])

  const restaurantName = (id: number) => restaurants.find((r) => r.id === id)?.name ?? `#${id}`
  // Mirrors the API rules. Administrators manage everyone in the group; owners manage the managers and team logins
  // at any restaurant they own (even if those people also work elsewhere); managers only see team logins.
  const ownerScoped = me?.role === 'Owner'
  const owns = (id: number) => restaurants.some((r) => r.id === id && r.canManage)
  const canEdit = (u: UserDto) => {
    if (isSuperAdmin) return true
    if (u.role === 'SuperAdmin') return false
    if (isGroupWide || u.id === me?.id) return true
    if (ownerScoped) return has('ManageStaff') && (u.role === 'Manager' || u.role === 'TeamMember') && (u.restaurantIds.length === 0 || u.restaurantIds.some(owns))
    return true
  }
  // Mapping a person to restaurants: owners and administrators, for anyone in a group (an owner's own restaurants are on the restaurant list).
  const canMap = (u: UserDto) => isAdmin && u.role !== 'SuperAdmin' && !(ownerScoped && u.id === me?.id)
  const canRemove = (u: UserDto) => canEdit(u) && u.id !== me?.id && (!ownerScoped || u.restaurantIds.every(owns))
  const notMine = (u: UserDto) =>
    ownerScoped && (u.role === 'Owner' || u.role === 'GroupAdmin' || !has('ManageStaff'))
      ? 'Managed by your investment group administrators'
      : `Managed by the owners of ${u.restaurantIds.map(restaurantName).join(', ')}`

  const setStatus = async () => {
    if (!suspending) return
    setBusy(true)
    try {
      await api.put(`/users/${suspending.id}/status`, { active: !suspending.isActive })
      setNotice(suspending.isActive ? `${suspending.displayName} is suspended and can no longer sign in anywhere.` : `${suspending.displayName}'s access is restored.`)
      setSuspending(null)
      await load()
    } catch (e) {
      setError((e as Error).message)
      setSuspending(null)
    } finally {
      setBusy(false)
    }
  }

  const remove = async () => {
    if (!removing) return
    setBusy(true)
    try {
      await api.delete(`/users/${removing.id}`)
      setNotice(`${removing.displayName} was removed.`)
      setRemoving(null)
      await load()
    } catch (e) {
      setError((e as Error).message)
    } finally {
      setBusy(false)
    }
  }

  return (
    <>
      <div className="page-head">
        <h1>All Staff</h1>
        <span className="grow" />
        {(!ownerScoped || has('ManageStaff')) && (
          <button type="button" className="btn btn-primary" onClick={() => setEditing('new')}>
            + Add user
          </button>
        )}
      </div>
      {!isAdmin && <Alert kind="info">As a manager you can create and reset the shared team login for your restaurants.</Alert>}
      {ownerScoped && (
        <Alert kind="info">
          You manage the managers and team logins at the restaurants you own: edit them, reset passwords, and suspend access, even if they also work at
          other owners' restaurants. Other owners and investment group administrators are managed by your investment group administrators.
        </Alert>
      )}
      {isSuperAdmin && !groupId && <Alert kind="info">Everyone in every group. To add or change people in a group, open it with "Impersonate" on Investment Groups.</Alert>}
      {error && <Alert kind="error" onClose={() => setError(null)}>{error}</Alert>}
      {notice && <Alert kind="success" onClose={() => setNotice(null)}>{notice}</Alert>}
      {users === null ? (
        <Spinner />
      ) : users.length === 0 ? (
        <Empty>No users yet.</Empty>
      ) : (
        <div className="table-wrap">
          <table>
            <thead>
              <tr>
                <th>User</th><th>Role</th><th>Restaurants</th><th>Can do</th><th>Last login</th><th></th>
              </tr>
            </thead>
            <tbody>
              {users.map((u) => (
                <tr key={u.id} className={u.isActive ? '' : 'inactive'}>
                  <td>
                    <strong>{u.displayName}</strong> {u.id === me?.id && <Badge kind="accent">you</Badge>}{' '}
                    {!u.isActive && <Badge kind="danger">suspended</Badge>} {u.mustChangePassword && <Badge kind="warn" title="Must pick a new password at next login">password reset</Badge>}
                    <div className="muted" style={{ fontSize: '0.8rem' }}>{signsInWith(u)}</div>
                  </td>
                  <td>
                    <RoleBadge role={u.role} />
                    {u.role === 'GroupAdmin' && u.restaurantIds.length > 0 && <> <RoleBadge role="Owner" title="This administrator is also an owner of one or more restaurants" /></>}
                  </td>
                  <td>
                    {/* Each restaurant as its own bubble, like the role beside it. */}
                    <div className="badge-list">
                      {u.role === 'SuperAdmin' ? (
                        <Badge kind="accent">Every group</Badge>
                      ) : u.role === 'GroupAdmin' ? (
                        <>
                          <Badge kind="accent">Every restaurant in the group</Badge>
                          {u.restaurantIds.map((id) => <Badge key={id} kind="ok" title="Also an owner of this restaurant">Owner: {restaurantName(id)}</Badge>)}
                        </>
                      ) : u.restaurantIds.length ? (
                        u.restaurantIds.map((id) => (
                          <Badge key={id} kind={ownerScoped && !owns(id) ? 'neutral' : 'accent'} title={ownerScoped && !owns(id) ? 'Owned by someone else' : undefined}>{restaurantName(id)}</Badge>
                        ))
                      ) : (
                        <Badge kind="neutral">None</Badge>
                      )}
                    </div>
                  </td>
                  <td style={{ maxWidth: 280 }}>
                    {u.role === 'Manager' ? (
                      u.permissionNames.length ? <span style={{ fontSize: '0.82rem' }}>{u.permissionNames.map(pretty).join(', ')}</span> : <span className="muted">Enter cards only</span>
                    ) : u.role === 'TeamMember' ? (
                      <span className="muted">Enter cards only</span>
                    ) : u.role === 'Owner' && catalog.some((p) => !p.ownersCan) ? (
                      <span style={{ fontSize: '0.82rem' }}>Everything except: {catalog.filter((p) => !p.ownersCan).map((p) => pretty(p.name)).join(', ')}</span>
                    ) : (
                      <span className="muted">Everything</span>
                    )}
                  </td>
                  <td>{u.lastLoginAt ? fmtDateTime(u.lastLoginAt) : <span className="muted">never</span>}</td>
                  <td>
                    {canEdit(u) ? (
                      <div className="row-actions">
                        <button type="button" className="btn btn-sm" onClick={() => setEditing(u)}>Edit</button>
                        {canMap(u) && (
                          <button type="button" className="btn btn-sm" onClick={() => setMapping(u)} aria-label={`Restaurants for ${u.displayName}`}
                            title={u.role === 'GroupAdmin' ? 'Choose the restaurants this administrator also owns' : 'Choose the restaurants this person is assigned to'}>
                            Restaurants
                          </button>
                        )}
                        <button type="button" className="btn btn-sm" onClick={() => setResetting(u)}>Reset password</button>
                        {u.id !== me?.id && (
                          <button type="button" className={`btn btn-sm ${u.isActive ? '' : 'btn-primary'}`} onClick={() => setSuspending(u)}>
                            {u.isActive ? 'Suspend' : 'Restore'}
                          </button>
                        )}
                        {canRemove(u) && (
                          <button type="button" className="btn btn-sm btn-danger" onClick={() => setRemoving(u)}>Remove</button>
                        )}
                      </div>
                    ) : (
                      <span className="muted" style={{ fontSize: '0.8rem' }}>{notMine(u)}</span>
                    )}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}

      {editing && (
        <UserModal
          user={editing === 'new' ? null : editing}
          restaurants={restaurants.filter((r) => r.isActive || (editing !== 'new' && editing.restaurantIds.includes(r.id)))}
          catalog={catalog}
          canSetPermissions={canSetPermissions}
          myRole={me?.role ?? 'TeamMember'}
          ownerScoped={ownerScoped}
          restaurantName={restaurantName}
          meId={me?.id}
          onClose={() => setEditing(null)}
          onSaved={(msg) => {
            setEditing(null)
            setNotice(msg)
            void load()
          }}
        />
      )}
      {mapping && (
        <MapRestaurantsModal
          user={mapping}
          restaurants={restaurants.filter((r) => r.isActive || mapping.restaurantIds.includes(r.id))}
          ownerScoped={ownerScoped}
          onClose={() => setMapping(null)}
          onSaved={(msg) => {
            setMapping(null)
            setNotice(msg)
            void load()
          }}
        />
      )}
      {resetting && (
        <ResetPasswordModal
          user={resetting}
          canWaive={canWaive(me?.role)}
          onClose={() => setResetting(null)}
          onSaved={(required) => {
            setNotice(
              resetting.role === 'TeamMember'
                ? `Password for the team login "${resetting.displayName}" was changed. Share it with the crew.`
                : required
                  ? `${resetting.displayName} will be asked to choose a new password at their next login.`
                  : `${resetting.displayName}'s password was set. They can keep using it.`,
            )
            setResetting(null)
            void load()
          }}
        />
      )}
      {suspending && (
        <Confirm
          title={suspending.isActive ? `Suspend ${suspending.displayName}?` : `Restore ${suspending.displayName}?`}
          danger={suspending.isActive}
          busy={busy}
          confirmLabel={suspending.isActive ? 'Suspend access' : 'Restore access'}
          message={
            suspending.isActive
              ? `${suspending.displayName} will be signed out and blocked from every restaurant they work at` +
                (suspending.restaurantIds.length ? ` (${suspending.restaurantIds.map(restaurantName).join(', ')})` : '') +
                '. Their entries and history are kept, and the owners of those restaurants see the suspension in the audit log.'
              : `${suspending.displayName} will be able to sign in again with their current password.`
          }
          onCancel={() => setSuspending(null)}
          onConfirm={() => void setStatus()}
        />
      )}
      {removing && (
        <Confirm
          title="Remove user?"
          danger
          busy={busy}
          confirmLabel="Remove"
          message={`Remove ${removing.displayName} (${signsInWith(removing)}) for good? They are taken off every restaurant and what they signed in with is freed. Their past entries and audit history are kept. To block someone temporarily, use Suspend instead.`}
          onCancel={() => setRemoving(null)}
          onConfirm={() => void remove()}
        />
      )}
    </>
  )
}

/** Map one person to restaurants: where they work, or (for an owner or an administrator) which restaurants they own. */
export function MapRestaurantsModal({ user, restaurants, ownerScoped, onClose, onSaved }: {
  user: UserDto
  restaurants: Pick<RestaurantDto, 'id' | 'name' | 'isActive' | 'canManage'>[]
  ownerScoped: boolean
  onClose: () => void
  onSaved: (message: string) => void
}) {
  const [ids, setIds] = useState<number[]>(user.restaurantIds)
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  // An owner maps people only at restaurants they own; the others are shown as they are.
  const mine = (r: { canManage?: boolean }) => !ownerScoped || Boolean(r.canManage)
  const toggle = (id: number) => setIds((s) => (s.includes(id) ? s.filter((x) => x !== id) : [...s, id]))
  const what = user.role === 'GroupAdmin' ? 'also owns' : user.role === 'Owner' ? 'owns' : user.role === 'TeamMember' ? 'is the team login for' : 'works at'
  const save = async () => {
    setBusy(true)
    setError(null)
    try {
      await api.put(`/users/${user.id}/restaurants`, { restaurantIds: ids })
      onSaved(`${user.displayName}’s restaurants were saved.`)
    } catch (e) {
      setError((e as Error).message)
      setBusy(false)
    }
  }
  return (
    <Modal title={`Restaurants · ${user.displayName}`} onClose={onClose}>
      <div className="grid">
        {error && <Alert kind="error">{error}</Alert>}
        <p className="muted" style={{ margin: 0 }}>
          Tick the restaurants {user.displayName} {what}.{' '}
          {user.role === 'GroupAdmin' ? 'An Investment Group Administrator sees and manages every restaurant either way; ticking one makes them one of its owners as well.'
            : user.role === 'Manager' ? 'A manager can work at one restaurant or at several.'
              : user.role === 'TeamMember' ? 'Usually one restaurant per team login.' : ''}
          {ownerScoped && restaurants.some((r) => !mine(r)) ? ' Restaurants you do not own are greyed out; their owners manage who works there.' : ''}
        </p>
        <div className="check-list" style={{ gridTemplateColumns: 'repeat(auto-fill, minmax(220px, 1fr))' }}>
          {restaurants.map((r) => (
            <label key={r.id} className="check" style={mine(r) ? undefined : { opacity: 0.55 }}>
              <input type="checkbox" checked={ids.includes(r.id)} disabled={!mine(r) || busy} onChange={() => toggle(r.id)} /> {r.name}{r.isActive ? '' : ' (inactive)'}
            </label>
          ))}
          {restaurants.length === 0 && <span className="muted">No restaurants in this group yet.</span>}
        </div>
        <div className="actions">
          <button type="button" className="btn" onClick={onClose} disabled={busy}>Cancel</button>
          <button type="button" className="btn btn-primary" onClick={() => void save()} disabled={busy}>{busy ? 'Saving…' : 'Save restaurants'}</button>
        </div>
      </div>
    </Modal>
  )
}

const pretty = (p: string) => p.replace(/([A-Z])/g, ' $1').trim()

function UserModal({ user, restaurants, catalog, canSetPermissions, myRole, ownerScoped, restaurantName, meId, onClose, onSaved }: {
  user: UserDto | null
  restaurants: RestaurantDto[]
  catalog: PermissionInfo[]
  /** This person chooses the permissions set manager by manager. */
  canSetPermissions: boolean
  myRole: Role
  /** Owners may only assign people to restaurants they own (their own account excepted). */
  ownerScoped: boolean
  restaurantName: (id: number) => string
  meId?: number
  onClose: () => void
  onSaved: (message: string) => void
}) {
  const [v, setV] = useState<UserRequest>({
    username: user?.username ?? '',
    displayName: user?.displayName ?? '',
    email: user?.email ?? '',
    password: '',
    role: user?.role ?? (myRole === 'Manager' ? 'TeamMember' : 'Manager'),
    permissions: user?.role === 'Manager' ? user.permissionNames : ['ViewComments', 'MarkResponded'],
    restaurantIds: user?.restaurantIds ?? (lockable(restaurants).length === 1 ? [lockable(restaurants)[0].id] : []),
    isActive: user?.isActive ?? true,
    requirePasswordChange: true,
  })
  // A new login starts with no kind chosen, so a shared team login is never created as a manager by accident.
  const [rolePicked, setRolePicked] = useState(Boolean(user))
  const hasEmail = Boolean(v.email?.trim())
  // People sign in with their email address and are never asked for a username. Only a shared team login, which
  // has no address, is given a login name.
  const team = v.role === 'TeamMember'
  const typedUsername = (v.username ?? '').trim()
  const showWaive = canWaive(myRole) && v.role !== 'TeamMember' && hasEmail && Boolean(v.password) && (!user || user.id !== meId)
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)

  // Restaurants this editor may tick or untick for this user.
  function lockable(list: RestaurantDto[]) {
    return list.filter((r) => !ownerScoped || r.canManage)
  }
  const editable = new Set(lockable(restaurants).map((r) => r.id))

  const togglePerm = (p: Permission) =>
    setV((s) => ({ ...s, permissions: s.permissions.includes(p) ? s.permissions.filter((x) => x !== p) : [...s.permissions, p] }))
  const toggleRestaurant = (id: number) =>
    setV((s) => ({ ...s, restaurantIds: s.restaurantIds.includes(id) ? s.restaurantIds.filter((x) => x !== id) : [...s.restaurantIds, id] }))

  const submit = async (e: FormEvent) => {
    e.preventDefault()
    setError(null)
    if (!rolePicked) return setError('Choose what kind of login this is.')
    if (!user && !v.password) return setError('A password is required for a new user.')
    if (!groupWideRole(v.role) && v.restaurantIds.length === 0) return setError('Pick at least one restaurant.')
    setBusy(true)
    try {
      // For an Investment Group Administrator the restaurants are the ones they also own.
      const body: UserRequest = {
        ...v, username: team ? typedUsername || null : null, email: v.email || null, password: v.password || null,
        restaurantIds: v.role === 'SuperAdmin' ? [] : v.restaurantIds,
      }
      if (user) await api.put(`/users/${user.id}`, body)
      else await api.post('/users', body)
      onSaved(
        user
          ? `${v.displayName} was updated.${v.password && user.role !== 'TeamMember' && user.id !== meId && v.requirePasswordChange ? ' They must choose a new password at next login.' : ''}`
          : v.role === 'TeamMember'
            ? `Team login "${v.username}" created. Share the login name and password with the crew at the restaurant.`
            : v.requirePasswordChange
              ? `${v.displayName} was created. They will be asked to choose a new password when they first sign in.`
              : `${v.displayName} was created. They can sign in with the password you set and keep it.`,
      )
    } catch (err) {
      setError((err as Error).message)
    } finally {
      setBusy(false)
    }
  }

  // Which roles this person may hand out. Only administrators change an existing account's role.
  const roles: Role[] =
    myRole === 'SuperAdmin' ? ['GroupAdmin', 'Owner', 'Manager', 'TeamMember'] // System Administrators are added on People
      : myRole === 'GroupAdmin' ? ['GroupAdmin', 'Owner', 'Manager', 'TeamMember']
        : myRole === 'Owner' ? ['Owner', 'Manager', 'TeamMember']
          : ['TeamMember']
  const roleLocked = !!user && (user.role === 'SuperAdmin' || (myRole !== 'SuperAdmin' && myRole !== 'GroupAdmin'))
  const elsewhere = user && ownerScoped && user.id !== meId ? user.restaurantIds.filter((id) => !editable.has(id)) : []

  return (
    <Modal title={user ? `Edit ${user.displayName}` : 'Add user'} onClose={onClose} wide>
      <form onSubmit={submit} className="grid">
        {error && <Alert kind="error">{error}</Alert>}
        {!user && (
          <fieldset className="role-choice">
            <legend>What kind of login is this?</legend>
            <div className="source-choice" role="radiogroup">
              {[...roles].reverse().map((r) => (
                <label key={r} className={rolePicked && v.role === r ? 'selected' : ''}>
                  <input
                    type="radio"
                    name="new-role"
                    value={r}
                    checked={rolePicked && v.role === r}
                    onChange={() => {
                      setV((s) => ({ ...s, role: r }))
                      setRolePicked(true)
                    }}
                  />
                  <span className="source-label">{r === 'TeamMember' ? 'Team Member (shared login)' : roleTitle(r)}</span>
                  <span className="source-hint">{ROLE_HELP[r]}</span>
                </label>
              ))}
            </div>
          </fieldset>
        )}
        {rolePicked && (
        <>
        <div className="form-row">
          {user && (
          <Field label="Role">
            <select value={v.role} onChange={(e) => setV((s) => ({ ...s, role: e.target.value as Role }))} disabled={roleLocked}>
              {roles.map((r) => (
                <option key={r} value={r}>{r === 'TeamMember' ? 'Team Member (shared login)' : roleTitle(r)}</option>
              ))}
              {roleLocked && !roles.includes(v.role) && <option value={v.role}>{roleTitle(v.role)}</option>}
            </select>
          </Field>
          )}
          <Field label="Access">
            <select value={v.isActive ? '1' : '0'} onChange={(e) => setV((s) => ({ ...s, isActive: e.target.value === '1' }))} disabled={user?.id === meId}>
              <option value="1">Active</option><option value="0">Suspended</option>
            </select>
          </Field>
        </div>
        {user && <p className="muted" style={{ margin: 0 }}>{ROLE_HELP[v.role]}{roleLocked && user && user.id !== meId ? ' Only an investment group administrator can change roles.' : ''}</p>}
        {elsewhere.length > 0 && (
          <Alert kind="info">
            {user!.displayName} also works at {elsewhere.map(restaurantName).join(', ')}. Those assignments stay as they are, but permission changes and
            suspension apply everywhere they work.
          </Alert>
        )}
        <div className="form-row">
          {team && (
            <Field label="Team login name" hint="e.g. team-joliet. The crew signs in with it.">
              <input value={v.username ?? ''} onChange={(e) => setV((s) => ({ ...s, username: e.target.value }))} required minLength={3} autoComplete="off" />
            </Field>
          )}
          <Field label="Display name" hint={v.role === 'TeamMember' ? 'e.g. Joliet crew' : undefined}>
            <input value={v.displayName} onChange={(e) => setV((s) => ({ ...s, displayName: e.target.value }))} required />
          </Field>
        </div>
        <div className="form-row">
          <Field label={team ? 'Email (optional)' : 'Email'} hint={team ? undefined : 'They sign in with it, and codes to change their password go to it.'}>
            <input type="email" value={v.email ?? ''} onChange={(e) => setV((s) => ({ ...s, email: e.target.value }))} autoComplete="off" required={!team && !(user && !user.email)} maxLength={100} />
          </Field>
          <Field
            label={user ? 'New password (leave blank to keep)' : 'Password'}
            hint={
              v.role === 'TeamMember'
                ? 'Shared with the crew; they will not be asked to change it.'
                : !hasEmail && user
                  ? 'With no email they keep this password (a new one needs a code sent by email).'
                  : v.requirePasswordChange || !canWaive(myRole)
                    ? 'They must change it at their next sign-in.'
                    : 'They can keep this password.'
            }
          >
            <input type="password" value={v.password ?? ''} onChange={(e) => setV((s) => ({ ...s, password: e.target.value }))} minLength={8} autoComplete="new-password" required={!user} />
          </Field>
          {showWaive && (
            <label className="check span2">
              <input type="checkbox" checked={v.requirePasswordChange ?? true} onChange={(e) => setV((s) => ({ ...s, requirePasswordChange: e.target.checked }))} />{' '}
              Require a new password at next sign-in
            </label>
          )}
        </div>
        {v.role === 'GroupAdmin' ? (
          <Field
            label="Also an owner of (optional)"
            hint="Investment Group administrators see and manage every restaurant in the group without being assigned. Tick a restaurant to make this person one of its owners as well: a second role, shown wherever the restaurant’s owners are listed."
          >
            <div className="check-list" style={{ gridTemplateColumns: 'repeat(auto-fill, minmax(220px, 1fr))' }}>
              {restaurants.map((r) => (
                <label key={r.id} className="check">
                  <input type="checkbox" checked={v.restaurantIds.includes(r.id)} onChange={() => toggleRestaurant(r.id)} /> {r.name}
                  {r.isActive ? '' : ' (inactive)'}
                </label>
              ))}
              {restaurants.length === 0 && <span className="muted">No restaurants in this group yet.</span>}
            </div>
          </Field>
        ) : groupWideRole(v.role) ? (
          <p className="muted" style={{ margin: 0 }}>System Administrators are not part of any group.</p>
        ) : (
          <Field
            label="Restaurants"
            hint={
              (v.role === 'TeamMember' ? 'Usually one restaurant per team login.' : v.role === 'Owner' ? 'The restaurants this person owns.' : 'Managers can work at several restaurants, including ones with different owners.') +
              (editable.size < restaurants.length ? ' Restaurants you do not own are greyed out; their owners manage who works there.' : '')
            }
          >
            <div className="check-list" style={{ gridTemplateColumns: 'repeat(auto-fill, minmax(220px, 1fr))' }}>
              {restaurants.map((r) => (
                <label key={r.id} className="check" style={editable.has(r.id) ? undefined : { opacity: 0.55 }}>
                  <input type="checkbox" checked={v.restaurantIds.includes(r.id)} disabled={!editable.has(r.id)} onChange={() => toggleRestaurant(r.id)} /> {r.name}
                  {r.isActive ? '' : ' (inactive)'}
                </label>
              ))}
              {restaurants.length === 0 && <span className="muted">No restaurants in this group yet.</span>}
            </div>
          </Field>
        )}
        {v.role === 'Manager' && (
          <Field label="Manager permissions" hint={canSetPermissions
            ? 'Every manager can enter cards. Tick what else this manager may do; it applies at every restaurant they work at. The greyed ones are decided for all managers in your investment group.'
            : 'Every manager can enter cards. What else each manager may do is chosen by your investment group’s administrators.'}>
            <div className="check-list">
              {catalog.filter((p) => p.forManagers).map((p) => {
                // Decided for every manager at once (all hold it, or none can), or ticked manager by manager.
                const decided = p.managers !== 'each'
                return (
                  <label key={p.name} className="check" style={decided || !canSetPermissions ? { opacity: 0.6 } : undefined}>
                    <input type="checkbox" checked={p.managers === 'all' || (p.managers === 'each' && v.permissions.includes(p.name))} disabled={decided || !canSetPermissions} onChange={() => togglePerm(p.name)} />
                    <span>
                      <strong>{pretty(p.name)}</strong> <span className="muted">— {p.description}</span>
                      {decided && <span className="muted small" style={{ display: 'block' }}>
                        {p.managers === 'all' ? 'All managers in your investment group can.' : p.managersSetBy === 'owners' ? 'No manager can, because owners in your investment group cannot.' : 'No manager in your investment group can.'}
                      </span>}
                    </span>
                  </label>
                )
              })}
            </div>
          </Field>
        )}
        </>
        )}
        <div className="actions">
          <button type="button" className="btn" onClick={onClose} disabled={busy}>Cancel</button>
          <button type="submit" className="btn btn-primary" disabled={busy}>{busy ? 'Saving…' : user ? 'Save' : 'Create user'}</button>
        </div>
      </form>
    </Modal>
  )
}

/** System and investment group administrators may set a password the person keeps (no forced change at next sign-in). */
function canWaive(role?: Role) {
  return role === 'SuperAdmin' || role === 'GroupAdmin'
}

export function ResetPasswordModal({ user, canWaive, onClose, onSaved }: { user: UserDto; canWaive: boolean; onClose: () => void; onSaved: (required: boolean) => void }) {
  const [password, setPassword] = useState('')
  const [requireChange, setRequireChange] = useState(true)
  const waivable = canWaive && user.role !== 'TeamMember'
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const submit = async (e: FormEvent) => {
    e.preventDefault()
    setBusy(true)
    setError(null)
    try {
      const required = waivable ? requireChange : user.role !== 'TeamMember'
      await api.put(`/users/${user.id}/password`, { password, requirePasswordChange: required })
      onSaved(required)
    } catch (err) {
      setError((err as Error).message)
    } finally {
      setBusy(false)
    }
  }
  return (
    <Modal title={`Reset password · ${user.displayName}`} onClose={onClose}>
      <form onSubmit={submit} className="grid">
        {error && <Alert kind="error">{error}</Alert>}
        <p className="muted">
          {user.role === 'TeamMember'
            ? 'This is the shared crew login. The new password takes effect immediately and the crew will not be asked to change it.'
            : waivable && !requireChange
              ? 'They can sign in with this password and keep it.'
              : 'The user will be asked to choose their own password the next time they sign in.'}
        </p>
        <Field label={waivable && !requireChange ? 'New password' : 'Temporary password'} hint="At least 8 characters.">
          <input type="password" value={password} onChange={(e) => setPassword(e.target.value)} minLength={8} required autoComplete="new-password" autoFocus />
        </Field>
        {waivable && (
          <label className="check">
            <input type="checkbox" checked={requireChange} onChange={(e) => setRequireChange(e.target.checked)} /> Require a new password at next sign-in
          </label>
        )}
        <div className="actions">
          <button type="button" className="btn" onClick={onClose} disabled={busy}>Cancel</button>
          <button type="submit" className="btn btn-primary" disabled={busy}>{busy ? 'Saving…' : 'Set password'}</button>
        </div>
      </form>
    </Modal>
  )
}
