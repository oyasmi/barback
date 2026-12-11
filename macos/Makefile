.PHONY: all bundle build test run check-strings sign clean

# Default: build dist/Barback.app and dist/Barback-<version>-<arch>.dmg (arm64, design.md §8.5).
all: bundle
	Scripts/package.sh

bundle:
	Scripts/build.sh

# Debug build of everything (library + app + test fixtures) — for development only.
build:
	swift build

# Full test suite: pure state-machine unit tests + real-process integration tests.
test:
	swift test

# Run the app directly from the debug build (dev only: no .app bundle, so system
# notifications and the login item are unavailable — see README "已知限制").
run:
	swift run BarbackApp

# Every Chinese UI string in Sources/ has an English entry with matching format specifiers
# (design.md §6.7).
check-strings:
	Scripts/check-strings.py

# Sign (Developer ID + Hardened Runtime), notarize and staple the dist/*.dmg.
# Requires DEVELOPER_ID_APPLICATION to be set in the environment.
# Depends on `bundle` (not `all`) so we don't build and immediately discard an unsigned DMG.
sign: bundle
	Scripts/sign-notarize.sh

clean:
	swift package clean
	rm -rf .build dist
