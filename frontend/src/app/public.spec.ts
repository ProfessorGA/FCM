import { HttpErrorResponse } from '@angular/common/http';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { describe, expect, it, vi } from 'vitest';
import { routes } from './app';
import { Api, SessionStore } from './core';
import { AuthPage } from './public';

async function openAuth(path: string, delivery: { delivery?: 'pickup'; verificationRequired?: boolean } | null = null) {
  const post = vi.fn().mockResolvedValue(delivery);
  TestBed.configureTestingModule({
    providers: [
      provideRouter(routes),
      { provide: Api, useValue: { post } },
      { provide: SessionStore, useValue: { unauthorized: signal(false) } },
    ],
  });
  const harness = await RouterTestingHarness.create();
  const page = await harness.navigateByUrl(path, AuthPage);
  return { harness, page, root: harness.routeNativeElement!, post };
}

describe('public authentication', () => {
  it('requires email and phone and keeps the optional strict verification flow', async () => {
    const { harness, page, root, post } = await openAuth('/register', { verificationRequired: true });
    const dialog = root.querySelector('dialog')!;
    const showModal = vi.fn(() => { dialog.open = true; });
    Object.defineProperty(dialog, 'showModal', { value: showModal });
    expect(root.querySelector('input[name="email"][type="email"][required]')).not.toBeNull();
    expect(root.querySelector('input[name="phone"][type="tel"][required]')).not.toBeNull();
    expect(root.textContent).toContain('Authorized Super Admins can review them');
    expect(root.querySelector('a[href="/resend-verification"]')).toBeNull();
    page.fullName = '  Test Member  ';
    page.username = '  test-member  ';
    page.email = '  member@example.test  ';
    page.phone = '  +1 202 555 0109  ';
    page.password = 'only-for-this-test';
    page.consentAccepted = true;
    await page.submit();
    harness.detectChanges();
    expect(post).toHaveBeenCalledWith('/auth/register', {
      fullName: 'Test Member', username: 'test-member', email: 'member@example.test', phone: '+1 202 555 0109',
      password: 'only-for-this-test', consentAccepted: true,
    });
    expect(showModal).toHaveBeenCalledOnce();
    expect(dialog.textContent).toContain('Verify your email');
    expect(dialog.textContent).toContain('An Admin will review your account after verification.');
    expect(dialog.querySelector('a[href="/login"]')?.textContent).toContain('Continue to sign in');
  });

  it('shows manual review and sign-in instructions when verification is disabled', async () => {
    const { harness, page, root } = await openAuth('/register', { verificationRequired: false });
    const dialog = root.querySelector('dialog')!;
    Object.defineProperty(dialog, 'showModal', { value: () => { dialog.open = true; } });
    await page.submit();
    harness.detectChanges();
    expect(dialog.open).toBe(true);
    expect(dialog.textContent).toContain('Admin approval pending');
    expect(dialog.textContent).toContain('You can sign in');
    expect(dialog.textContent).not.toContain('verification link');
  });

  it('tells users when email delivery blocks legacy password recovery', async () => {
    const { harness, page, root, post } = await openAuth('/forgot-password');
    post.mockRejectedValue(new HttpErrorResponse({ status: 503, error: { title: 'Email delivery is unavailable.' } }));
    await page.submit();
    harness.detectChanges();
    expect(root.querySelector('[role="alert"]')?.textContent).toContain('Email delivery is currently unavailable.');
  });

  it('accepts allowed username and recovery code characters in both pattern modes', async () => {
    const { harness, page, root } = await openAuth('/login');
    page.factor.set(true);
    harness.detectChanges();
    const username = root.querySelector<HTMLInputElement>('input[name=username]')!;
    const factor = root.querySelector<HTMLInputElement>('input[name=factor]')!;
    for (const flags of ['', 'v']) {
      const usernamePattern = new RegExp(`^(?:${username.pattern})$`, flags);
      const factorPattern = new RegExp(`^(?:${factor.pattern})$`, flags);
      expect(usernamePattern.test('Alice.b_c-d')).toBe(true);
      expect(usernamePattern.test('Alice@home')).toBe(false);
      expect(factorPattern.test('123456')).toBe(true);
      expect(factorPattern.test('A-_'.repeat(14) + 'Z')).toBe(true);
      expect(factorPattern.test('12345')).toBe(false);
    }
    expect(root.querySelector('a[href="/resend-verification"]')).toBeNull();
    expect(root.querySelector<HTMLInputElement>('input[name=shareLocation]')!.checked).toBe(true);
  });

  it('uses the resend endpoint and keeps the response generic', async () => {
    const { harness, page, root, post } = await openAuth('/resend-verification');
    page.email = '  member@example.test  ';
    await page.submit();
    harness.detectChanges();
    expect(post).toHaveBeenCalledWith('/auth/resend-verification', { email: 'member@example.test' });
    expect(root.textContent).toContain('If the email address is eligible, a verification link will be sent by email.');
    expect(root.textContent).not.toContain('.local/dev-mail');
  });

  it.each([
    ['/resend-verification', '/auth/resend-verification', 'verification'],
    ['/forgot-password', '/auth/forgot', 'reset'],
  ])('shows local pickup instructions for %s', async (path, endpoint, link) => {
    const { harness, page, root, post } = await openAuth(path, { delivery: 'pickup' });
    page.email = 'member@example.test';
    await page.submit();
    harness.detectChanges();
    expect(post.mock.calls[0][0]).toBe(endpoint);
    expect(root.textContent).toContain(`If the email address is eligible, a ${link} link will be saved locally.`);
    expect(root.textContent).toContain('.local/dev-mail');
  });
});
