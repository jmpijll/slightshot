# Build, sign and release Slightshot.
#
# Everything runs through Swift Package Manager plus the scripts in Scripts/,
# so no Xcode project file needs to be kept in sync.

SHELL := /bin/bash
VERSION ?= $(or $(shell git describe --tags --abbrev=0 2>/dev/null | sed 's/^v//'),0.0.0)
APP := build/Slightshot.app
DMG := build/Slightshot-$(VERSION).dmg

.PHONY: help build run app dmg notarize release icon lint test clean

help:
	@echo "make build       debug build"
	@echo "make run         build and launch the app bundle"
	@echo "make app         build and sign Slightshot.app for version $(VERSION)"
	@echo "make dmg         build the signed disk image"
	@echo "make notarize    notarise and staple the disk image"
	@echo "make release     app + dmg + notarize"
	@echo "make icon        regenerate app, menu bar and README artwork"
	@echo "make test        run Swift tests, Python release/packaging tests and icon check"
	@echo "make lint        run SwiftLint in strict mode"
	@echo "make clean       remove build artefacts"

build:
	swift build

app:
	VERSION=$(VERSION) ./Scripts/bundle.sh

run: app
	open $(APP)

dmg: app
	VERSION=$(VERSION) ./Scripts/make_dmg.sh

notarize:
	./Scripts/notarize.sh $(DMG)

release: app
	./Scripts/notarize.sh $(APP)
	VERSION=$(VERSION) ./Scripts/make_dmg.sh
	./Scripts/notarize.sh $(DMG)
	@echo "==> $(DMG) is ready to publish"

icon:
	@rm -rf build/AppIcon.iconset
	@mkdir -p build
	swift Scripts/make_icon.swift build/AppIcon.iconset
	iconutil -c icns -o Resources/AppIcon.icns build/AppIcon.iconset
	@rm -rf build/AppIcon.iconset
	@echo "==> Wrote Resources/AppIcon.icns"

test:
	swift test
	python3 -m unittest discover -s Tests -v
	python3 Scripts/generate_ui_icons.py --check

lint:
	@command -v swiftlint > /dev/null || { echo "swiftlint not installed (brew install swiftlint)" >&2; exit 1; }
	swiftlint --strict --quiet

clean:
	@target="$(CURDIR)/$(APP)/Contents/MacOS/Slightshot"; \
	if [[ -e "$$target" ]] && ps -Ao command= | awk -v target="$$target" '$$0 == target || index($$0, target " ") == 1 { found = 1; exit } END { exit !found }'; then \
		echo "error: $(APP) is currently running. Quit Slightshot before running make clean." >&2; \
		exit 1; \
	fi
	swift package clean
	rm -rf build .build
