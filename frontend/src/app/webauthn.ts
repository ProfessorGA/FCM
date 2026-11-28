import { errorMessage } from './core';

export function passkeysSupported(): boolean {
  return window.isSecureContext && typeof PublicKeyCredential !== 'undefined'
    && typeof navigator.credentials?.get === 'function'
    && typeof navigator.credentials?.create === 'function';
}

export async function createPasskey(options: PublicKeyCredentialCreationOptionsJSON, signal?: AbortSignal) {
  const publicKey = typeof PublicKeyCredential.parseCreationOptionsFromJSON === 'function'
    ? PublicKeyCredential.parseCreationOptionsFromJSON(options) : creationOptions(options);
  const credential = await navigator.credentials.create({ publicKey, signal });
  return serializeCredential(credential);
}

export async function getPasskey(options: PublicKeyCredentialRequestOptionsJSON, signal?: AbortSignal) {
  const publicKey = typeof PublicKeyCredential.parseRequestOptionsFromJSON === 'function'
    ? PublicKeyCredential.parseRequestOptionsFromJSON(options) : requestOptions(options);
  const credential = await navigator.credentials.get({ publicKey, signal });
  return serializeCredential(credential);
}

export function passkeyError(error: unknown) {
  if (error instanceof DOMException) {
    switch (error.name) {
      case 'AbortError':
      case 'NotAllowedError': return 'The passkey request ended. Try again or use your password.';
      case 'InvalidStateError': return 'This passkey may already be registered. Choose another passkey.';
      case 'NotSupportedError': return 'This browser or authenticator cannot complete the passkey request.';
      case 'SecurityError': return 'Passkeys are unavailable at this site address.';
    }
  }
  return errorMessage(error, 'The passkey request could not be completed. Try again.');
}

function decode(value: string): ArrayBuffer {
  const binary = atob(value.replace(/-/g, '+').replace(/_/g, '/'));
  const bytes = Uint8Array.from(binary, character => character.charCodeAt(0));
  return bytes.buffer;
}

function encode(buffer: ArrayBuffer): string {
  const binary = Array.from(new Uint8Array(buffer), value => String.fromCharCode(value)).join('');
  return btoa(binary).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
}

function descriptorOptions(options: PublicKeyCredentialDescriptorJSON[]): PublicKeyCredentialDescriptor[] {
  return options.map(({ id, transports }) => ({
    id: decode(id), type: 'public-key', transports: transports as AuthenticatorTransport[] | undefined,
  }));
}

function creationOptions(options: PublicKeyCredentialCreationOptionsJSON): PublicKeyCredentialCreationOptions {
  return {
    rp: options.rp,
    user: { ...options.user, id: decode(options.user.id) },
    challenge: decode(options.challenge),
    pubKeyCredParams: options.pubKeyCredParams,
    timeout: options.timeout,
    authenticatorSelection: options.authenticatorSelection,
    attestation: options.attestation as AttestationConveyancePreference | undefined,
    excludeCredentials: options.excludeCredentials ? descriptorOptions(options.excludeCredentials) : undefined,
    extensions: { credProps: options.extensions?.credProps },
  };
}

function requestOptions(options: PublicKeyCredentialRequestOptionsJSON): PublicKeyCredentialRequestOptions {
  return {
    challenge: decode(options.challenge),
    rpId: options.rpId,
    timeout: options.timeout,
    userVerification: options.userVerification as UserVerificationRequirement | undefined,
    allowCredentials: options.allowCredentials ? descriptorOptions(options.allowCredentials) : undefined,
  };
}

function serializeCredential(credential: Credential | null): unknown {
  if (!credential || credential.type !== 'public-key' || !('response' in credential)) {
    throw new DOMException('No public key credential was returned.', 'NotAllowedError');
  }
  const key = credential as PublicKeyCredential;
  if (typeof key.toJSON === 'function') return key.toJSON();
  const baseResponse = { clientDataJSON: encode(key.response.clientDataJSON) };
  const response = 'attestationObject' in key.response
    ? attestationResponse(key.response as AuthenticatorAttestationResponse, baseResponse)
    : assertionResponse(key.response as AuthenticatorAssertionResponse, baseResponse);
  return {
    id: key.id, rawId: encode(key.rawId), type: 'public-key', authenticatorAttachment: key.authenticatorAttachment,
    response, clientExtensionResults: key.getClientExtensionResults(),
  };
}

function attestationResponse(response: AuthenticatorAttestationResponse, base: { clientDataJSON: string }) {
  return {
    ...base, attestationObject: encode(response.attestationObject), transports: response.getTransports?.() ?? [],
  };
}

function assertionResponse(response: AuthenticatorAssertionResponse, base: { clientDataJSON: string }) {
  return {
    ...base, authenticatorData: encode(response.authenticatorData), signature: encode(response.signature),
    userHandle: response.userHandle ? encode(response.userHandle) : null,
  };
}
