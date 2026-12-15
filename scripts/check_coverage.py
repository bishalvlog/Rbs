#!/usr/bin/env python3
"""NFR-MNT-02 gate: at least 70% line coverage on Rbs.Application + Rbs.Domain, 100% (lines and branches) on BillCalculator.

Coverlet lists async state machines and lambdas as separate classes that repeat the same source lines,
so lines are counted once per (file, line number) and count as covered when any entry was hit.

Usage: python3 scripts/check_coverage.py <coverage.cobertura.xml>
"""
import sys
import xml.etree.ElementTree as ET

LAYERS = ("Rbs.Application", "Rbs.Domain")
BILLING_FILE = "Billing/BillCalculator.cs"
MIN_LAYER = 0.70


def main(path: str) -> int:
    root = ET.parse(path).getroot()
    hits: dict[tuple[str, str], bool] = {}
    branches_ok: dict[tuple[str, str], bool] = {}
    for package in root.iter("package"):
        if package.get("name") not in LAYERS:
            continue
        for cls in package.iter("class"):
            filename = cls.get("filename", "").replace("\\", "/")
            for line in cls.iter("line"):
                key = (filename, line.get("number", ""))
                hits[key] = hits.get(key, False) or int(line.get("hits", "0")) > 0
                cond = line.get("condition-coverage")
                if cond:
                    branches_ok[key] = branches_ok.get(key, False) or cond.startswith("100%")
    if not hits:
        print("No Application/Domain classes in the report", file=sys.stderr)
        return 1
    covered = sum(hits.values())
    layer_rate = covered / len(hits)
    billing = [k for k in hits if k[0].endswith(BILLING_FILE)]
    billing_hit = sum(hits[k] for k in billing)
    billing_branches = all(v for k, v in branches_ok.items() if k[0].endswith(BILLING_FILE))
    print(f"Application + Domain line coverage: {layer_rate:.1%} ({covered}/{len(hits)}), required {MIN_LAYER:.0%}")
    print(f"BillCalculator: {billing_hit}/{len(billing)} lines, all branches covered: {billing_branches}")
    ok = layer_rate >= MIN_LAYER and billing and billing_hit == len(billing) and billing_branches
    print("Coverage gate passed" if ok else "Coverage gate FAILED")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main(sys.argv[1]))
