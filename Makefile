# macOS build. No installation or desktop actions.
PYTHON ?= python3
.PHONY: all test doctor test-window
DEMO = dist/SkydiveTest.app/Contents
all: dist/skydive dist/skydive-target dist/skydive-mcp dist/skydive-extras $(DEMO)/MacOS/SkydiveTest

dist/skydive-extras: macos/Extras.swift
	mkdir -p dist
	xcrun swiftc -O $< -o $@

$(DEMO)/MacOS/SkydiveTest: macos/SelfTest.swift macos/Info.plist
	mkdir -p $(DEMO)/MacOS
	cp macos/Info.plist $(DEMO)/Info.plist
	xcrun swiftc -O $< -o $@

dist/extras-tests: macos/Extras.swift qa/ExtrasTests.swift
	mkdir -p dist
	xcrun swiftc -D EXTRAS_TESTS $^ -o $@

# Swift requires the top-level executable source to be named main.swift in a multi-file build.
dist/main.swift: vendor/skydive-cli/skydive.swift
	mkdir -p dist
	cp $< $@

BRIDGE_SOURCES = dist/main.swift macos/Window.swift macos/Dispatch.swift macos/Session.swift
dist/skydive: $(BRIDGE_SOURCES) Makefile
	xcrun swiftc -O -D SKYDIVE_MCP $(BRIDGE_SOURCES) -o $@

dist/skydive-target: macos/Target.swift macos/Window.swift Makefile
	mkdir -p dist
	xcrun swiftc -O macos/Target.swift macos/Window.swift -o $@

dist/skydive-mcp: macos/skydive-mcp Makefile
	mkdir -p dist
	install -m 755 $< $@

doctor: all
	dist/skydive-mcp --doctor

dist/dispatch-tests: $(BRIDGE_SOURCES) qa/MacDispatchTests.swift qa/MacComposerEvents.swift Makefile
	xcrun swiftc -D SKYDIVE_TESTS -D SKYDIVE_MCP $(BRIDGE_SOURCES) qa/MacDispatchTests.swift qa/MacComposerEvents.swift -o $@

test: all dist/dispatch-tests dist/extras-tests
	$(MAKE) -C vendor/skydive-cli test
	dist/dispatch-tests
	dist/extras-tests
	$(PYTHON) -B -m unittest discover -s qa -p 'test_*.py'

# Opt-in. Opens a temporary local AppKit window, never dispatches a desktop task.
test-window: all dist/mac-exercise
	$(PYTHON) -B qa/mac_contract.py
	$(PYTHON) -B qa/mac_window.py
	$(PYTHON) -B qa/mac_exercise.py

dist/mac-exercise: qa/MacExercise.swift
	mkdir -p dist
	xcrun swiftc -O $< -o $@

.PHONY: package
package: all
	$(PYTHON) -B macos/package.py


# Opt-in real key delivery to a private child without a visible desktop window.
.PHONY: test-composer
test-composer: dist/dispatch-tests
	dist/dispatch-tests --test-composer
