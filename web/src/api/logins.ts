/**
 * What to show under a person's name: what they sign in with. People sign in with their email address, so that is
 * shown and a username never is; only a shared team login, which has no address, shows its login name. (Someone with
 * no address on file is shown the name they were given before, since it is all they have.)
 */
export const signsInWith = (u: { username: string; email?: string | null; role?: string | null }): string =>
  u.role === 'TeamMember' || !u.email?.trim() ? u.username : u.email.trim()
