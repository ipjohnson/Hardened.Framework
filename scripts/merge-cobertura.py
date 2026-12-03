#!/usr/bin/env python3
"""
Merge the Cobertura file each test project writes into one, the same whatever order they are read in.

`dotnet dotnet-coverage merge` was used for this and its result depended on the order it read the
files in, which it chooses itself. A Cobertura condition records a percentage, not which arm ran,
so two files that each cover half of one jump cannot be combined exactly. dotnet-coverage 18.9.0
drops the line's conditions when it meets that pair, and a file merged in later cannot put them
back. Merged in one order, Hardened.Web.StaticContent had 208 branches; in another, 166, and the
gate failed on 96.5% against 97.1% with every branch covered.

This merge is order-independent. A line's hits are summed. Each condition takes the highest
coverage any file gave it, which is exact unless two files covered different halves of the same
jump, where it counts one arm of two. A line with more than one switch does not say how many
arms each switch has, so it takes the highest covered count any file gave the line.

Usage:
    python3 scripts/merge-cobertura.py --output coverage-merged/Hardened.cobertura.xml coverage/*.cobertura.xml
"""

import argparse
import pathlib
import re
import sys
import time
import xml.etree.ElementTree as ET

CONDITION_COVERAGE = re.compile(r"\((\d+)/(\d+)\)")


class Line:
    def __init__(self, element: ET.Element):
        self.hits = 0
        self.total = 0
        self.covered = 0
        self.conditions: dict[str, tuple[str, float]] = {}
        self.add(element)

    def add(self, element: ET.Element) -> None:
        self.hits += int(element.get("hits", "0"))

        coverage = element.get("condition-coverage")
        if element.get("branch") != "True" or coverage is None:
            return

        covered, total = (int(n) for n in CONDITION_COVERAGE.search(coverage).groups())
        if self.total and total != self.total:
            sys.exit(f"Line {element.get('number')} has {self.total} branches in one file and {total} in another.")
        self.total = total
        self.covered = max(self.covered, covered)

        for condition in element.iter("condition"):
            number = condition.get("number")
            percent = float(condition.get("coverage", "0%").rstrip("%"))
            kind, best = self.conditions.get(number, (condition.get("type"), 0.0))
            self.conditions[number] = (kind, max(best, percent))

    def covered_branches(self) -> int:
        kinds = [kind for kind, _ in self.conditions.values()]
        switches = kinds.count("switch")
        if switches > 1 or not self.conditions:
            return self.covered

        jumps = len(kinds) - switches
        switch_arms = self.total - 2 * jumps
        covered = 0
        for kind, percent in self.conditions.values():
            arms = switch_arms if kind == "switch" else 2
            covered += round(percent * arms / 100)
        return max(min(covered, self.total), self.covered)

    def write(self, element: ET.Element) -> None:
        for child in list(element):
            element.remove(child)
        element.attrib.pop("condition-coverage", None)

        element.set("hits", str(self.hits))
        if not self.total:
            element.set("branch", "False")
            return

        covered = self.covered_branches()
        element.set("branch", "True")
        element.set("condition-coverage", f"{percent(covered, self.total)}% ({covered}/{self.total})")
        conditions = ET.SubElement(element, "conditions")
        for number in sorted(self.conditions, key=int):
            kind, best = self.conditions[number]
            ET.SubElement(conditions, "condition", {"number": number, "type": kind, "coverage": f"{best:g}%"})


def percent(covered: int, total: int) -> str:
    return f"{100 * covered / total:.2f}".rstrip("0").rstrip(".")


def rate(covered: int, total: int) -> str:
    return str(covered / total) if total else "1"


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    parser.add_argument("--output", required=True)
    parser.add_argument("files", nargs="+")
    args = parser.parse_args()

    sources: set[str] = set()
    templates: dict[tuple[str, str, str], ET.Element] = {}
    lines: dict[tuple[str, str, str], dict[str, Line]] = {}

    for path in sorted(args.files):
        root = ET.parse(path).getroot()
        sources.update(source.text for source in root.iter("source") if source.text)
        for package in root.iter("package"):
            for cls in package.find("classes"):
                key = (package.get("name"), cls.get("name"), cls.get("filename"))
                if key not in templates or len(cls.find("lines")) > len(templates[key].find("lines")):
                    templates[key] = cls
                merged = lines.setdefault(key, {})
                for element in cls.find("lines"):
                    number = element.get("number")
                    if number in merged:
                        merged[number].add(element)
                    else:
                        merged[number] = Line(element)

    coverage = ET.Element("coverage")
    sources_element = ET.SubElement(coverage, "sources")
    for source in sorted(sources):
        ET.SubElement(sources_element, "source").text = source
    packages = ET.SubElement(coverage, "packages")

    totals = [0, 0, 0, 0]
    for package_name in sorted({key[0] for key in templates}):
        package = ET.SubElement(packages, "package", {"name": package_name})
        classes = ET.SubElement(package, "classes")
        package_totals = [0, 0, 0, 0]
        complexity = 0

        for key in sorted(key for key in templates if key[0] == package_name):
            cls = templates[key]
            merged = lines[key]
            for element in cls.iter("line"):
                merged[element.get("number")].write(element)

            counts = [
                sum(1 for line in merged.values() if line.hits),
                len(merged),
                sum(line.covered_branches() for line in merged.values() if line.total),
                sum(line.total for line in merged.values()),
            ]
            cls.set("line-rate", rate(counts[0], counts[1]))
            cls.set("branch-rate", rate(counts[2], counts[3]))
            complexity += int(cls.get("complexity", "0"))
            package_totals = [a + b for a, b in zip(package_totals, counts)]
            classes.append(cls)

        package.set("line-rate", rate(package_totals[0], package_totals[1]))
        package.set("branch-rate", rate(package_totals[2], package_totals[3]))
        package.set("complexity", str(complexity))
        totals = [a + b for a, b in zip(totals, package_totals)]

    coverage.set("line-rate", rate(totals[0], totals[1]))
    coverage.set("branch-rate", rate(totals[2], totals[3]))
    coverage.set("lines-covered", str(totals[0]))
    coverage.set("lines-valid", str(totals[1]))
    coverage.set("branches-covered", str(totals[2]))
    coverage.set("branches-valid", str(totals[3]))
    coverage.set("version", "1.9")
    coverage.set("timestamp", str(int(time.time())))

    ET.indent(coverage)
    pathlib.Path(args.output).parent.mkdir(parents=True, exist_ok=True)
    ET.ElementTree(coverage).write(args.output, encoding="utf-8", xml_declaration=True)
    print(f"Merged {len(args.files)} files into {args.output}: {len(templates)} classes in {len(packages)} assemblies.")


if __name__ == "__main__":
    main()
