# MacDock Companion (Android)

Sends the phone notifications to MacDock over Bluetooth Classic (RFCOMM). No internet permission.

Service UUID: `6d616364-6f63-4b01-9a3e-70686f6e6531`. One JSON object per line:
`{"t":"hello","name":..}`, `{"t":"n","key","app","title","text","time","silent"}`, `{"t":"gone","key"}`, `{"t":"ping"}`.

## Build
JDK 17 and Android SDK platform 35; set `sdk.dir` in `local.properties`, then run `gradlew.bat assembleRelease`. Signed with `keystoremacdock-release.jks` (password in `keystorekeystore.properties`); back both up, updates need the same key.
The APK is copied here as `MacDockCompanion.apk`.

## Use
1. Pair the phone in Windows Settings > Bluetooth.
2. Turn on MacDock Settings > Phone notifications.
3. Install the APK, allow notification access (Android 13+ may first need App info > menu > Allow restricted settings), choose the PC, turn the switch on.

Installing: Play Protect may still show a one-time "unrecognized app" prompt for apps from outside the Play Store.
Tap "More details" > "Install anyway". If there is no such button, install over USB with `adb install MacDockCompanion.apk`.
Uninstall any earlier debug copy first (a different signature will not install over it).
If notification access is greyed out: phone Settings > Apps > MacDock > three dots > Allow restricted settings.
