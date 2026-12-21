# macOS build. No installation or desktop actions.
.PHONY: all test
all: dist/skydive dist/skydive-target

dist/skydive: vendor/skydive-cli/skydive.swift
	mkdir -p dist
	xcrun swiftc -O $< -o $@

dist/skydive-target: macos/Target.swift
	mkdir -p dist
	xcrun swiftc -O $< -o $@

test: all
	$(MAKE) -C vendor/skydive-cli test
	python3 -B -m unittest discover -s qa -p 'test_*.py'
