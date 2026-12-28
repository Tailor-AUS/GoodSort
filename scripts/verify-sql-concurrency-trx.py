#!/usr/bin/env python3
"""Verify SqlConcurrencyTests ran and passed from a single-pass VSTest TRX file.

Exits 0 only when at least one SqlConcurrencyTests test executed and every one
of them has outcome == 'Passed'. Exits 1 on missing TRX, XML errors, zero tests
discovered, any skipped/inconclusive/not-executed result, or any failure.
"""

from __future__ import annotations

import sys
import xml.etree.ElementTree as ET
from pathlib import Path

DEFAULT_TRX = "src/GoodSort.Api.Tests/TestResults/test-results.trx"


def local_name(tag: str) -> str:
    if "}" in tag:
        return tag.rsplit("}", 1)[1]
    return tag


def main(argv: list[str]) -> int:
    trx_path = Path(argv[1] if len(argv) > 1 else DEFAULT_TRX)
    if not trx_path.is_file():
        print(
            f"::error title=TRX results missing::Expected test results file '{trx_path}' was not found. "
            "Cannot confirm SqlConcurrencyTests executed."
        )
        return 1

    try:
        tree = ET.parse(trx_path)
    except ET.ParseError as exc:
        print(f"::error title=TRX parse failed::Could not parse '{trx_path}': {exc}")
        return 1

    root = tree.getroot()

    # Map UnitTest id -> (className, methodName) from <TestDefinitions>.
    test_meta: dict[str, tuple[str, str]] = {}
    for elem in root.iter():
        if local_name(elem.tag) == "UnitTest":
            test_id = elem.attrib.get("id", "")
            class_name = ""
            method_name = ""
            for child in elem.iter():
                if local_name(child.tag) == "TestMethod":
                    class_name = child.attrib.get("className", "")
                    method_name = child.attrib.get("name", "")
                    break
            if test_id:
                test_meta[test_id] = (class_name, method_name)

    total = 0
    passed = 0
    skipped = 0
    failed = 0
    non_passed_details: list[str] = []

    for elem in root.iter():
        if local_name(elem.tag) != "UnitTestResult":
            continue
        test_id = elem.attrib.get("testId", "")
        test_name = elem.attrib.get("testName", "")
        class_name, method_name = test_meta.get(test_id, ("", ""))

        haystack = f"{class_name}.{method_name} {test_name}"
        if "SqlConcurrencyTests" not in haystack:
            continue

        total += 1
        outcome = elem.attrib.get("outcome", "")
        if outcome == "Passed":
            passed += 1
        elif outcome in ("NotExecuted", "Inconclusive", "Warning", "Pending"):
            skipped += 1
            non_passed_details.append(f"{outcome}: {test_name or haystack.strip()}")
        else:
            failed += 1
            non_passed_details.append(f"{outcome or 'Unknown'}: {test_name or haystack.strip()}")

    print(f"SqlConcurrencyTests summary: total={total} passed={passed} skipped={skipped} failed={failed}")

    if total == 0:
        print(
            "::error title=Concurrency tests did not execute::"
            "No SqlConcurrencyTests results were found in the TRX file, so nothing verified the money-path races."
        )
        return 1

    if skipped > 0:
        print(
            "::error title=Concurrency tests skipped::"
            "SqlConcurrencyTests had skipped/not-executed test(s). GOODSORT_TEST_SQL may be unset or SQL Server "
            "unreachable, so nothing verified the money-path races."
        )
        for line in non_passed_details:
            print(f"  - {line}")
        return 1

    if failed > 0 or passed != total:
        print(
            "::error title=Concurrency tests failed::"
            "One or more SqlConcurrencyTests did not pass."
        )
        for line in non_passed_details:
            print(f"  - {line}")
        return 1

    return 0


if __name__ == "__main__":
    raise SystemExit(main(sys.argv))
