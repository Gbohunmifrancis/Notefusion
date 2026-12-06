import { useEffect, useState } from 'react';
import { Linking } from 'react-native';
import { CommonActions } from '@react-navigation/native';
import { navigationRef } from './notificationLink';
import { referralCodeFromUrl } from './referralCode';
import { pendingReferralStore } from './pendingReferralStore';

/**
 * notefusion://invite/CODE — a singer's referral link opened on a phone with the app. The code
 * is kept in the pending store and the singer is routed to Register with it filled in, held
 * until the signed-out stack exists (a link that drained while the splash still showed would
 * find no navigator and be lost), like `useChoirDeepLink`.
 *
 * It never attributes by itself: the code is only sent when the singer signs up, by email or by
 * Google, and an account that already exists has nothing to attribute. So a signed-in singer
 * opening someone else's link gets nothing from it, and the code is not even kept.
 */
export function useReferralDeepLink(ready: boolean, signedIn: boolean): void {
  const [pending, setPending] = useState<string | null>(null);

  useEffect(() => {
    Linking.getInitialURL()
      .then((url) => {
        const code = referralCodeFromUrl(url);
        if (code) setPending(code);
      })
      .catch(() => undefined);
    const sub = Linking.addEventListener('url', ({ url }) => {
      const code = referralCodeFromUrl(url);
      if (code) setPending(code);
    });
    return () => sub.remove();
  }, []);

  useEffect(() => {
    if (!ready || !pending || !navigationRef.isReady()) return;
    const code = pending;
    setPending(null);
    if (signedIn) return;
    pendingReferralStore.save(code);
    // Signed out, the root's only screen is `Tabs` = AuthNavigator, so Register is reached through it
    // (React Navigation 7 never navigates into a child navigator by a bare screen name).
    navigationRef.dispatch(
      CommonActions.navigate({ name: 'Tabs', params: { screen: 'Register', params: { ref: code } } }),
    );
  }, [ready, pending, signedIn]);
}
