# Google sign-in: setup

Homey signs people in with Google. Google proves who someone is; Homey decides who may come in. **Only a buyer whose Google email is on file can sign in.** Everyone else is turned away with one plain message. There is no "anyone at this domain" rule and no wildcard.

Homey never sees a Google password. It receives a verified email address and nothing else it keeps (no tokens are stored).

## What you set up once (about 10 minutes, free, no billing)

You do this in your own Google account. Nobody else, including Claude, can do it for you, and the secret must never go in a file that is committed or in a chat.

1. Go to <https://console.cloud.google.com/> signed in as `mike@lorengo.com`.
2. **Create a project** (top bar, project picker, New project). Name it `Homey`.
3. **Consent screen.** Menu, APIs and Services, **OAuth consent screen** (Google may now call this "Google Auth Platform", Branding):
   - **Audience / user type: External.** (Your partner has a different Google account, so Internal would lock them out.)
   - App name `Homey`, support email and developer contact: your address.
   - **Publishing status: leave it in Testing.** In Testing only the accounts you list can sign in, which is exactly what you want, and Google's app verification does not apply.
   - **Test users:** add your own Google address and your partner's. (Up to 100 are allowed.)
   - Scopes: the defaults (`openid`, `email`, `profile`) are enough. Add nothing else.
4. **Create the client.** APIs and Services, **Credentials**, Create credentials, **OAuth client ID**:
   - Application type: **Web application**. Name: `Homey web`.
   - **Authorized redirect URIs** (exactly, including the path):
     - `http://localhost:5201/signin-google` (running on your PC)
     - `https://<your-fly-app>.fly.dev/signin-google` (add this when the app is deployed; it needs `https` and the real host name)
   - Leave "Authorized JavaScript origins" empty. Homey's flow runs on the server.
   - Click Create. Google shows a **Client ID** and a **Client secret**. Copy both.

## Where the values go

On your PC, in the git-ignored `.env`:

```
Authentication__Google__ClientId=<the client id>.apps.googleusercontent.com
Authentication__Google__ClientSecret=<the client secret>
```

(`.env.example` shows the shape. When Homey is deployed, they become Fly secrets instead.) Start Homey with `.\local-env.ps1`, which loads `.env` and passes these to the web app. With neither set, only the local development sign-in is offered, and in any non-development environment the site refuses everyone.

## Who may sign in

The allow-list is the email on each buyer in the database. Manage it with the admin command (addresses are masked on screen unless you add `--show-emails`):

```
dotnet run --project src/Homey.Admin -- members list
dotnet run --project src/Homey.Admin -- members set-email Mike mike@lorengo.com
dotnet run --project src/Homey.Admin -- members add "Partner" partner@gmail.com
dotnet run --project src/Homey.Admin -- members clear-email Partner
```

It reads the database connection from `HOMEY_CONNECTION` (or `ConnectionStrings__Homey`). `clear-email` removes someone's ability to sign in without deleting them or anything they rated.

Both Google addresses must also be listed as **test users** in step 3, or Google itself will refuse them before Homey is involved.

## How a sign-in works, and what is checked

1. You press **Sign in with Google** (a form post with an antiforgery token).
2. Google asks you to choose an account and returns you to `/signin-google`.
3. Homey keeps Google's answer in a short-lived cookie (10 minutes) and sends you to `/signin/complete`.
4. There it requires a **verified** email, looks it up in the allow-list (exact match, ignoring capitalization), signs you in as that buyer, and deletes the temporary cookie. If anything is missing, unverified or unlisted, you are sent back with the same message each time, so the page never reveals which emails are on the list.
5. Your session is a 30-day, HTTP-only, SameSite=Lax cookie (Secure everywhere except local development). The return address is fixed to the home page and cannot be changed from the request.

If you deploy behind Fly's proxy, set `Web__TrustForwardedHeaders=true` so Homey tells Google the `https` callback address. Leave it off otherwise. With it on, `X-Forwarded-For` and `X-Forwarded-Proto` are believed only when the request comes from a private network address (the proxy's side), never from the open internet, and the host is never taken from a header. If sign-in fails with Google's "redirect_uri_mismatch" (callback shows `http`), the proxy is outside those ranges: set `Web__KnownProxyNetworks__0=<its CIDR>`. Not verified on a real Fly machine yet.

## Troubleshooting

| What you see | Likely cause |
|---|---|
| Google says "redirect_uri_mismatch" | The address in step 4 does not match exactly (scheme, host, port, `/signin-google`) |
| Google says "access blocked" or "app not verified" | The account is not in the **Test users** list |
| Homey says "That Google account is not allowed" | The email is not on a buyer. Check `members list --show-emails` |
| The Google button is missing | The client id or secret is not set (both are needed) |
| You are bounced back to sign-in after Google | The session cookie is Secure but you are on plain `http` outside `localhost` |
