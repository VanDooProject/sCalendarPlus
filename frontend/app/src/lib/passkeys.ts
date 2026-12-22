/** The browser's side of WebAuthn; the api produces the options and checks the resulting credentials. */

/** Browsers with the JSON helpers of WebAuthn Level 3 (all current ones); others don't get to see passkeys. */
export function passkeysSupported(): boolean {
  return (
    typeof PublicKeyCredential !== 'undefined' &&
    'parseCreationOptionsFromJSON' in PublicKeyCredential &&
    'parseRequestOptionsFromJSON' in PublicKeyCredential
  )
}

/** The user closed the browser's dialog, or let it time out. */
export class PasskeyCancelledError extends Error {}

/** The device already holds a passkey for this account. */
export class PasskeyExistsError extends Error {}

export function createPasskey(options: unknown): Promise<unknown> {
  return run(() =>
    navigator.credentials.create({
      publicKey: PublicKeyCredential.parseCreationOptionsFromJSON(
        options as PublicKeyCredentialCreationOptionsJSON,
      ),
    }),
  )
}

export function getPasskey(options: unknown): Promise<unknown> {
  return run(() =>
    navigator.credentials.get({
      publicKey: PublicKeyCredential.parseRequestOptionsFromJSON(
        options as PublicKeyCredentialRequestOptionsJSON,
      ),
    }),
  )
}

async function run(ceremony: () => Promise<Credential | null>): Promise<unknown> {
  try {
    const credential = (await ceremony()) as PublicKeyCredential | null
    if (!credential) throw new PasskeyCancelledError()
    return credential.toJSON()
  } catch (error) {
    if (error instanceof DOMException) {
      if (error.name === 'NotAllowedError' || error.name === 'AbortError') {
        throw new PasskeyCancelledError()
      }
      if (error.name === 'InvalidStateError') throw new PasskeyExistsError()
    }
    throw error
  }
}
