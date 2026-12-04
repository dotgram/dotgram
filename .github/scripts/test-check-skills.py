#!/usr/bin/env python3
"""Exercise the package gate with malformed archives as well as valid skills."""

import importlib.util
import sys
import tempfile
import unittest
import zipfile
from pathlib import Path


sys.dont_write_bytecode = True

spec = importlib.util.spec_from_file_location("check_skills", Path(__file__).with_name("check-skills.py"))
checker = importlib.util.module_from_spec(spec)
spec.loader.exec_module(checker)


class SkillPackageTests(unittest.TestCase):
	def package(self, files, owners=None):
		with tempfile.TemporaryDirectory() as directory:
			package = Path(directory) / "Example.1.0.0.nupkg"
			with zipfile.ZipFile(package, "w") as archive:
				for path, text in files.items():
					archive.writestr(path, text)
			checker.check_package(package, {"example"}, {} if owners is None else owners)

	def files(self, body="", header="name: example\ndescription: Read examples when building a parser."):
		return {"skills/example/SKILL.md": "---\n" + header + "\n---\n" + body}

	def test_links_work_in_package_and_copied_skill(self):
		files = self.files("[guide](docs/task.md#task)\n[guide][task]\n[task]: <docs/task.md>\n")
		files["skills/example/docs/task.md"] = "[entry](../SKILL.md)\n![image](image%20file.md)\n"
		files["skills/example/docs/image file.md"] = "Example.\n"
		self.package(files)

	def test_frontmatter_and_encoding(self):
		for header in (
			"name: other\ndescription: Read examples.",
			"name: example",
			"name: example\ndescription: ",
			"name: example\ndescription: " + "x" * 1025,
			"name: example\ndescription: Read: examples.",
			"name: example\ndescription: Read # examples.",
			"name: example\ndescription: Read examples:",
			"name: example\ndescription: Read\n  examples.",
			"name: example\ndescription: Read\ndescription: Examples.",
			"name: example\ndescription: [Examples]",
			"name: example\ndescription: Read\x00examples.",
		):
			with self.subTest(header=header), self.assertRaises(ValueError):
				self.package(self.files(header=header))
		with self.assertRaises(ValueError):
			self.package({"skills/example/SKILL.md": "\ufeff---\nname: example\ndescription: Read examples.\n---\n"})
		self.package(self.files(header="name: example\ndescription: " + "x" * 1024))

	def test_root_copy_and_shared_name_are_rejected(self):
		files = self.files()
		files["SKILL.md"] = files["skills/example/SKILL.md"]
		with self.assertRaises(ValueError):
			self.package(files)
		with self.assertRaises(ValueError):
			self.package({"SKILL.md": "Example."})
		with self.assertRaises(ValueError):
			self.package(self.files(), {"example": "Other.1.0.0.nupkg"})

	def test_missing_or_escaping_links_are_rejected(self):
		for body in (
			"[missing](docs/task.md)",
			"[outside](../../README.md)",
			"[outside](%2e%2e/%2e%2e/README.md)",
			"[outside](/README.md)",
			"[outside](../other/SKILL.md)",
			"[reference][guide]\n[guide]: ../README.md",
			'<a href="../README.md">outside</a>',
		):
			with self.subTest(body=body), self.assertRaises(ValueError):
				self.package(self.files(body))

	def test_external_links_anchors_and_code_samples(self):
		self.package(self.files(
			"[web](https://example.org/guide.md) [anchor](#examples)\n"
			"`[example](missing.md)`\n```markdown\n[example](missing.md)\n```\n"
			"~~~markdown\n[example](missing.md)\n~~~\n"))


class PackageCoverageTests(unittest.TestCase):
	def setUp(self):
		directory = tempfile.TemporaryDirectory()
		self.addCleanup(directory.cleanup)
		self.root = Path(directory.name)
		self.artifacts = self.root / "artifacts"
		self.artifacts.mkdir()

	def project(self, name, items="", properties=""):
		path = self.root / "src" / name / (name + ".csproj")
		path.parent.mkdir(parents=True)
		path.write_text("<Project><PropertyGroup>" + properties
			+ "</PropertyGroup><ItemGroup>" + items + "</ItemGroup></Project>", encoding="utf-8")

	def package(self, name, files=None, version="1.0.0"):
		with zipfile.ZipFile(self.artifacts / (name + "." + version + ".nupkg"), "w") as archive:
			archive.writestr(name + ".nuspec",
				'<package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">'
				+ "<metadata><id>" + name + "</id></metadata></package>")
			for path, text in (files or {}).items():
				archive.writestr(path, text)

	def test_pack_items_determine_packages_and_skills(self):
		self.project("New", '<None Include="skills/**/*.md" Pack="true" '
			+ 'PackagePath="skills/example/%(RecursiveDir)%(Filename)%(Extension)" />',
			"<PackageId>Custom.Id</PackageId>")
		self.project("Plain", '<None Pack="false" PackagePath="skills/ignored/" />')
		self.project("Guard", properties="<IsPackable>false</IsPackable>")
		packages = checker.package_skills(self.root)
		self.assertEqual({"Custom.Id": {"example"}, "Plain": set()}, packages)
		self.package("Custom.Id", SkillPackageTests().files())
		self.package("Plain")
		checker.check_packages(self.artifacts, packages)

		# A new project must undergo the same content checks as the existing ones.
		self.package("Custom.Id", SkillPackageTests().files(header="name: wrong"))
		with self.assertRaisesRegex(ValueError, "frontmatter name"):
			checker.check_packages(self.artifacts, packages)

	def test_undeclared_skills_in_any_archive_are_rejected(self):
		self.project("Plain")
		packages = checker.package_skills(self.root)
		for package_id in ("Plain", "Unlisted"):
			with self.subTest(package_id=package_id):
				self.package("Plain")
				self.package(package_id, SkillPackageTests().files())
				with self.assertRaisesRegex(ValueError, "unexpected skill path"):
					checker.check_packages(self.artifacts, packages)

	def test_declared_skill_and_package_must_be_present(self):
		self.project("New", '<Content><Pack>true</Pack><PackagePath>skills/example/</PackagePath></Content>')
		packages = checker.package_skills(self.root)
		with self.assertRaisesRegex(ValueError, "missing packed packages: New"):
			checker.check_packages(self.artifacts, packages)
		self.package("New")
		with self.assertRaisesRegex(ValueError, "expected exactly one skills/example/SKILL.md"):
			checker.check_packages(self.artifacts, packages)

	def test_multiple_versions_are_rejected(self):
		self.project("Plain")
		self.package("Plain")
		self.package("Plain", version="2.0.0")
		with self.assertRaisesRegex(ValueError, "expected exactly one packed version"):
			checker.check_packages(self.artifacts, checker.package_skills(self.root))


if __name__ == "__main__":
	unittest.main()
