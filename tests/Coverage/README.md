# Private release checks

Use a temporary CPython 3.14.11 test environment and retain the system Python with GTK 3 and PyGObject for native UI tests. The measured setup used Ruff 0.17.8, mypy 2.5.0, coverage 7.18.1, cryptography 51.0.1, psutil 7.2.2, types-psutil 7.2.2.20261223 and types-PyYAML 6.0.12.20261226. Install the GTK 3 type information separately in the analysis environment when the native application uses system GI bindings.

```bash
python3 -m pip install --no-deps --config-settings=config=Gtk3 PyGObject-stubs==2.20.0
```

For the same static checks as audit.sh, start at the project root with Bash. Keep all project Python files in scope, including the build tools and tests.

```bash
root=$PWD
mapfile -t files < <(find "$root/src" "$root/update" "$root/tools" "$root/tests" -type f -name '*.py' -not -path '*/obj/*' -not -path '*/bin/*' | sort)
files+=("$root/Update-BraveFilters.py")
cd dist/Windows
ruff check --no-cache "${files[@]}"
mypy --cache-dir=/dev/null --explicit-package-bases "${files[@]}"
```

Use the private release build described in tools/WindowsUpdate/README.md with the additional argument `-warnaserror` to check compiler diagnostics for both systems. The installer name must be `MultiTunnelDL-<version>-x64.exe`. Signed installers from 0.8.37 still use the previous naming convention. Verify both forms of the installed folder with tests/Coverage/upgrade.py using only the verified private releases. Never use an active installation as a fixture.
