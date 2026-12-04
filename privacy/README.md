# Privacy policy

`index.html` is the public privacy policy for the Voltage phone apps and Voltage Server, which
Google Play and the App Store need. It also covers account deletion (`index.html#delete`), which
Play asks for as a separate web link.

## Publishing it with GitHub Pages

1. In this repository on GitHub: Settings → Pages → Build and deployment → Source "Deploy from a
   branch", branch `main`, folder `/ (root)` → Save.
2. After a minute the policy is at `https://<your-github-name>.github.io/<repository>/privacy/`
   (the page loads nothing from elsewhere).
3. Put that address into the phone apps project (a separate project) and make new app releases:
   - `gradle.properties` → `voltage.privacyPolicyUrl=https://…/privacy/` (Android: Profile →
     Privacy gets a "Read the full privacy policy" button),
   - `ios/Voltage/Info.plist` → `PrivacyPolicyURL` (the same for iPhone).
4. And into the stores: Play Console → App content → Privacy policy, and Data deletion →
   `https://…/privacy/#delete`; App Store Connect → App Privacy → Privacy Policy URL.

## Contact address

The contact address at the bottom isn't written out in the HTML: a tiny script puts it together
for readers, so simple address-harvesting bots don't find it (without scripts it shows
"santeri (at) ala-turkia.fi"). To change it, edit both the text and the script there.

## Keeping it in step with the apps

The short version shown in the apps (Profile → Privacy) is in the apps project:
`app/.../ui/screens/PrivacyScreen.kt` and `ios/Voltage/UI/ModerationViews.swift` (`PrivacyView`).
If the policy changes, change those too.
