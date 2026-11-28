import { afterEach, describe, expect, it, vi } from 'vitest';
import { createPasskey, getPasskey, passkeyError } from './webauthn';

const bytes = (...values: number[]) => Uint8Array.from(values).buffer;

afterEach(() => vi.unstubAllGlobals());

describe('WebAuthn browser transport', () => {
  it('passes native request options and sends the credential JSON through unchanged', async () => {
    const parsed = { challenge: bytes(255, 238) };
    const options = { challenge: '_-4', userVerification: 'required' };
    const json = { id: 'native-id', type: 'public-key', response: { signature: '_-4' } };
    const parseRequestOptionsFromJSON = vi.fn().mockReturnValue(parsed);
    const get = vi.fn().mockResolvedValue({ type: 'public-key', response: {}, toJSON: () => json });
    vi.stubGlobal('PublicKeyCredential', { parseRequestOptionsFromJSON });
    vi.stubGlobal('navigator', { credentials: { get } });
    const signal = new AbortController().signal;
    expect(await getPasskey(options, signal)).toEqual(json);
    expect(parseRequestOptionsFromJSON).toHaveBeenCalledWith(options);
    expect(get).toHaveBeenCalledWith({ publicKey: parsed, signal });
  });

  it('converts registration buffers for browsers that expose WebAuthn without the JSON helpers', async () => {
    const create = vi.fn().mockResolvedValue({
      id: '_w', type: 'public-key', rawId: bytes(255), authenticatorAttachment: 'platform',
      response: { clientDataJSON: bytes(1), attestationObject: bytes(255, 238), getTransports: () => ['internal'] },
      getClientExtensionResults: () => ({ credProps: { rk: true } }),
    });
    vi.stubGlobal('PublicKeyCredential', {});
    vi.stubGlobal('navigator', { credentials: { create } });
    const registration = await createPasskey({
      rp: { name: 'FCM' }, user: { id: 'AQI', name: 'river', displayName: 'River' }, challenge: '_-4',
      pubKeyCredParams: [{ type: 'public-key', alg: -7 }],
      excludeCredentials: [{ type: 'public-key', id: '_w', transports: ['internal'] }],
    });
    const { publicKey } = create.mock.calls[0][0] as CredentialCreationOptions;
    expect(publicKey?.challenge).toEqual(bytes(255, 238));
    expect(publicKey?.user.id).toEqual(bytes(1, 2));
    expect(publicKey?.excludeCredentials?.[0].id).toEqual(bytes(255));
    expect(registration).toEqual({
      id: '_w', rawId: '_w', type: 'public-key', authenticatorAttachment: 'platform',
      response: { clientDataJSON: 'AQ', attestationObject: '_-4', transports: ['internal'] },
      clientExtensionResults: { credProps: { rk: true } },
    });
  });

  it('keeps password fallback clear when a browser cancels the ceremony', () => {
    expect(passkeyError(new DOMException('private details', 'NotAllowedError'))).toContain('use your password');
  });
});
