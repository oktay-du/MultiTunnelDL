package main

import (
	"bufio"
	"bytes"
	"crypto/sha256"
	_ "embed"
	"encoding/json"
	"fmt"
	"io"
	"os"
	"os/exec"
	"path/filepath"
	"runtime"
	"sort"
	"strings"
	"syscall"
	"unsafe"
)

//go:embed files.json
var manifest []byte

const folder = "MultiTunnelDL-Getrennt-0841"

type blob struct {
	N uint32
	P *byte
}

func require(ok bool, reason string) {
	if !ok {
		panic(reason)
	}
}
func valid(err error) {
	require(err == nil, "Dateizugriff fehlgeschlagen. Beide Apps schliessen und Speicherort pruefen.")
}
func utf(s string) *uint16 { p, e := syscall.UTF16PtrFromString(s); valid(e); return p }
func systemDLL(name string) *syscall.LazyDLL {
	var b [260]uint16
	n, _, _ := syscall.NewLazyDLL("kernel32.dll").NewProc("GetSystemDirectoryW").Call(uintptr(unsafe.Pointer(&b[0])), uintptr(len(b)))
	require(n > 0 && n < uintptr(len(b)), "Windows-Systemordner nicht verfuegbar.")
	return syscall.NewLazyDLL(filepath.Join(syscall.UTF16ToString(b[:]), name))
}
func local() string {
	var buf [260]uint16
	r, _, _ := systemDLL("shell32.dll").NewProc("SHGetFolderPathW").Call(0, 0x1c, 0, 0, uintptr(unsafe.Pointer(&buf[0])))
	require(r == 0, "Lokaler Datenordner nicht verfuegbar.")
	return syscall.UTF16ToString(buf[:])
}
func protect(data []byte, enc bool) []byte {
	require(len(data) > 0 && len(data) <= 32<<20, "Profildatei ist leer oder zu gross.")
	in := blob{uint32(len(data)), &data[0]}
	var out blob
	action := "CryptUnprotectData"
	if enc {
		action = "CryptProtectData"
	}
	ok, _, _ := systemDLL("crypt32.dll").NewProc(action).Call(uintptr(unsafe.Pointer(&in)), 0, 0, 0, 0, 1, uintptr(unsafe.Pointer(&out)))
	runtime.KeepAlive(data)
	require(ok != 0 && out.P != nil, "Windows-Datenschutz meldet einen Fehler. Nur das eigene Standardprofil im selben Windows-Konto verwenden.")
	defer syscall.LocalFree(syscall.Handle(uintptr(unsafe.Pointer(out.P))))
	raw := unsafe.Slice(out.P, out.N)
	defer clear(raw)
	return bytes.Clone(raw)
}
func checkPath(path string) {
	vol := filepath.VolumeName(path)
	require(filepath.IsAbs(path) && len(vol) == 2 && vol[1] == ':' && !strings.Contains(path[2:], ":"), "Nur lokale Laufwerke zugelassen.")
	disk, _, _ := syscall.NewLazyDLL("kernel32.dll").NewProc("GetDriveTypeW").Call(uintptr(unsafe.Pointer(utf(vol + "\\"))))
	require(disk == 3, "Nur lokale Festplatten zugelassen.")
	for p := path; len(p) > 3; p = filepath.Dir(p) {
		attr, e := syscall.GetFileAttributes(utf(p))
		valid(e)
		require(attr&syscall.FILE_ATTRIBUTE_REPARSE_POINT == 0, "Umleitungen im Dateipfad abgelehnt.")
	}
}
func absent(path string) bool {
	_, e := os.Lstat(path)
	if os.IsNotExist(e) {
		return true
	}
	valid(e)
	return false
}
func read(path string, limit int64) []byte {
	checkPath(path)
	f, e := os.Open(path)
	valid(e)
	defer f.Close()
	info, e := f.Stat()
	valid(e)
	require(info.Mode().IsRegular() && info.Size() <= limit, "Unerwartetes Dateiformat oder zu grosse Datei.")
	var fi syscall.ByHandleFileInformation
	valid(syscall.GetFileInformationByHandle(syscall.Handle(f.Fd()), &fi))
	require(fi.NumberOfLinks == 1, "Mehrfach verlinkte Datei abgelehnt.")
	data, e := io.ReadAll(io.LimitReader(f, limit+1))
	valid(e)
	require(int64(len(data)) == info.Size(), "Datei wurde veraendert.")
	return data
}
func object(raw []byte) map[string]json.RawMessage {
	dec := json.NewDecoder(bytes.NewReader(raw))
	t, e := dec.Token()
	require(e == nil && t == json.Delim('{'), "Unbekanntes Profilformat.")
	result := map[string]json.RawMessage{}
	seen := map[string]bool{}
	for dec.More() {
		tok, e := dec.Token()
		k, ok := tok.(string)
		id := strings.ToLower(k)
		require(e == nil && ok && !seen[id], "Mehrdeutige JSON-Felder abgelehnt.")
		seen[id] = true
		var v json.RawMessage
		require(dec.Decode(&v) == nil, "Ungueltige Profildaten.")
		result[k] = v
	}
	t, e = dec.Token()
	require(e == nil && t == json.Delim('}'), "Ungueltige Profildaten.")
	_, e = dec.Token()
	require(e == io.EOF, "Weitere JSON-Daten abgelehnt.")
	return result
}

var ranges = map[string][2]int{"parallel": {1, 32}, "perHost": {1, 32}, "slowKiB": {0, 100000}, "downloadLimitKiB": {0, 1000000}, "hlsMaximumHeight": {0, 8640}, "hlsSegmentRetries": {0, 10}, "hlsConnections": {1, 8}, "httpConnections": {1, 8}, "hlsLiveMinutes": {0, 1440}, "usenetConnections": {1, 8}, "torrentPeers": {1, 80}, "torrentRequestWindow": {1, 32}}

func filter(data []byte) map[string]any {
	s := object(object(data)["settings"])
	clean := map[string]any{}
	for k, lim := range ranges {
		if raw, ok := s[k]; ok {
			var n int
			require(string(raw) != "null" && json.Unmarshal(raw, &n) == nil && n >= lim[0] && n <= lim[1], "Zahl ausserhalb des erlaubten Bereichs: "+k)
			clean[k] = n
		}
	}
	for _, k := range []string{"httpResume", "ftpResume", "httpUseServerFileTime"} {
		if raw, ok := s[k]; ok {
			require(string(raw) == "true" || string(raw) == "false", "Ungueltiger Schalter: "+k)
			clean[k] = string(raw) == "true"
		}
	}
	if raw, ok := s["fileCollision"]; ok {
		var v string
		require(json.Unmarshal(raw, &v) == nil && (v == "ask" || v == "rename" || v == "skip"), "Unbekannte Konfliktregel.")
		clean["fileCollision"] = v
	}
	require(len(clean) > 0, "Keine bekannten Einstellungen im Standardprofil.")
	return clean
}
func load(home string) (map[string]any, string) {
	checkPath(home)
	src := read(filepath.Join(home, "state.bin"), 32<<20)
	plain := protect(src, false)
	defer clear(plain)
	lang := ""
	p := filepath.Join(home, "ui-language.txt")
	if !absent(p) {
		lang = strings.TrimSpace(strings.TrimPrefix(string(read(p, 16)), "\ufeff"))
		require(lang == "de" || lang == "tr" || lang == "ar" || lang == "en", "Unbekannte Sprache.")
	}
	return filter(plain), lang
}
func encode(x any) []byte { data, e := json.Marshal(x); valid(e); return data }
func save(p string, data []byte) {
	f, e := os.OpenFile(p, os.O_CREATE|os.O_EXCL|os.O_WRONLY, 0600)
	valid(e)
	_, e = f.Write(data)
	if e == nil {
		e = f.Sync()
	}
	ce := f.Close()
	valid(e)
	valid(ce)
	require(bytes.Equal(read(p, 32<<20), data), "Schreibkontrolle fehlgeschlagen.")
}
func writeNew(parent, target string, values map[string]any, lang string) {
	checkPath(parent)
	require(absent(target), "Ziel existiert. Kein Ueberschreiben.")
	stage, e := os.MkdirTemp(parent, "MTDL-Import-")
	valid(e)
	defer func() {
		if stage != "" {
			os.RemoveAll(stage)
		}
	}()
	checkPath(stage)
	s := map[string]any{}
	for k, v := range values {
		s[k] = v
	}
	s["folder"] = filepath.Join(target, "Downloads")
	for _, k := range []string{"direct", "startAsAdministrator", "unsafeRouting", "allowPhysicalUnderlay", "autoAccounts", "clipboardSuggestions", "torrentDht", "torrentDhtMaintenance", "torrentUdpTrackers"} {
		s[k] = false
	}
	s["requireApplicationVpn"] = true
	s["probeIntervalMinutes"] = 0
	s["speedProbeIntervalMinutes"] = 0
	plain := encode(map[string]any{"settings": s, "probeScheduleMigrated": true})
	require(bytes.Equal(encode(filter(plain)), encode(values)), "Datenpruefung fehlgeschlagen.")
	sealed := protect(plain, true)
	require(bytes.Equal(protect(sealed, false), plain), "Schutzpruefung fehlgeschlagen.")
	valid(os.Mkdir(filepath.Join(stage, "Downloads"), 0700))
	for _, sub := range []string{"Sicherung", "Profil"} {
		path := filepath.Join(stage, sub)
		valid(os.Mkdir(path, 0700))
		save(filepath.Join(path, "state.bin"), sealed)
		if lang != "" {
			save(filepath.Join(path, "ui-language.txt"), []byte(lang))
		}
	}
	valid(syscall.MoveFile(utf(stage), utf(target)))
	stage = ""
}
func lockSource(home string) *os.File {
	checkPath(home)
	p := filepath.Join(home, "engine.lock")
	if absent(p) {
		return nil
	}
	checkPath(p)
	f, e := os.Open(p)
	require(e == nil, "Das alte Profil ist in Benutzung. Bitte auch den Infobereich und die CLI schliessen.")
	return f
}
func verifyApp() string {
	exe, e := os.Executable()
	valid(e)
	root := filepath.Dir(exe)
	checkPath(root)
	known := map[string]string{}
	valid(json.Unmarshal(manifest, &known))
	require(len(known) == 695, "Installationsinventar unvollstaendig.")
	valid(filepath.WalkDir(root, func(p string, d os.DirEntry, e error) error {
		valid(e)
		if p == exe {
			return nil
		}
		checkPath(p)
		if d.IsDir() {
			return nil
		}
		rel, e := filepath.Rel(root, p)
		valid(e)
		rel = filepath.ToSlash(rel)
		require(!strings.EqualFold(rel, "Windows/web.config"), "Geschuetzte alte Windows/web.config gefunden. Nichts loeschen oder uebernehmen. In einen neuen leeren Ordner installieren.")
		h, ok := known[rel]
		require(ok, "Unbekannte Dateien im Programmordner. Nur den Profilstarter neben die frische Installation legen.")
		f, e := os.Open(p)
		valid(e)
		defer f.Close()
		sum := sha256.New()
		_, e = io.Copy(sum, f)
		valid(e)
		require(strings.EqualFold(fmt.Sprintf("%x", sum.Sum(nil)), h), "Eine Programmdatei weicht von 0.8.42 ab.")
		delete(known, rel)
		return nil
	}))
	require(len(known) == 0, "Die Installation ist unvollstaendig. Den Helfer neben MultiTunnelDL starten.exe legen.")
	return filepath.Join(root, "dist", "Windows", "MultiTunnelDL.exe")
}
func launch(path, app, mode string) {
	profile := filepath.Join(path, "Profil")
	checkPath(profile)
	checkPath(filepath.Join(profile, "state.bin"))
	checkPath(filepath.Join(path, "Downloads"))
	cmd := exec.Command(app)
	if mode == "--schema" || mode == "--capabilities" {
		cmd = exec.Command(filepath.Join(filepath.Dir(app), "multitunneldl-cli.exe"), strings.TrimPrefix(mode, "--"))
		cmd.Stdout = os.Stdout
		cmd.Stderr = os.Stderr
	}
	cmd.Dir = filepath.Dir(app)
	cmd.Env = []string{"MULTITUNNELDL_DATA=" + profile}
	for _, k := range []string{"SystemRoot", "WINDIR", "TEMP", "TMP", "USERPROFILE", "APPDATA", "LOCALAPPDATA", "ProgramData", "ProgramFiles", "ProgramFiles(x86)", "ProgramW6432", "USERNAME", "USERDOMAIN", "HOMEDRIVE", "HOMEPATH", "COMPUTERNAME", "PUBLIC", "OS"} {
		if v := os.Getenv(k); v != "" {
			cmd.Env = append(cmd.Env, k+"="+v)
		}
	}
	cmd.Env = append(cmd.Env, "PATH="+filepath.Join(os.Getenv("SystemRoot"), "System32"))
	if mode == "--schema" || mode == "--capabilities" {
		require(cmd.Run() == nil, "CLI-Diagnose fehlgeschlagen.")
		return
	}
	valid(cmd.Start())
	valid(cmd.Process.Release())
	fmt.Println("MultiTunnelDL 0.8.42 mit getrenntem Profil gestartet.")
}

var input = bufio.NewScanner(os.Stdin)

func confirm(want string) bool {
	fmt.Println("Zum Bestaetigen " + want + " eingeben. Sonst Enter zum Abbrechen.")
	return input.Scan() && input.Text() == want
}
func run() int {
	mode := ""
	if len(os.Args) == 2 {
		mode = os.Args[1]
	}
	require(len(os.Args) <= 2 && (mode == "" || mode == "--preview" || mode == "--import" || mode == "--empty" || mode == "--start" || mode == "--schema" || mode == "--capabilities" || mode == "--verify"), "Optionen: --preview, --import, --empty, --start, --verify, --schema, --capabilities")
	parent := local()
	checkPath(parent)
	target := filepath.Join(parent, folder)
	if mode == "--verify" {
		verifyApp()
		fmt.Println("MultiTunnelDL 0.8.42: Installationsinventar geprueft.")
		return 0
	}
	if mode == "--start" || mode == "--schema" || mode == "--capabilities" || (mode == "" && !absent(target)) {
		require(!absent(target), "Noch kein getrenntes Profil erstellt.")
		launch(target, verifyApp(), mode)
		return 0
	}
	if mode == "" {
		fmt.Println("Noch kein getrenntes Profil. Mit --empty ohne Uebernahme oder explizit mit --import beginnen.")
		input.Scan()
		return 2
	}
	if mode == "--empty" {
		require(absent(target), "Ziel existiert. Kein Ueberschreiben.")
		verifyApp()
		fmt.Println("Neues getrenntes Profil ohne Lesen der alten Daten erstellen?")
		if !confirm("NEU") {
			return 2
		}
		writeNew(parent, target, map[string]any{"parallel": 6, "fileCollision": "rename"}, "")
		fmt.Println("Profil erstellt. Fuer den Start immer diesen Profilstarter verwenden.")
		return 0
	}
	fmt.Println("MultiTunnelDL 0.8.42 | Vorschau des Standardprofils")
	require(os.Getenv("MULTITUNNELDL_DATA") == "", "Benutzerdefinierter Datenordner aktiv. Keine automatische Uebernahme.")
	home := filepath.Join(parent, "MultiTunnelDL")
	lock := lockSource(home)
	if lock != nil {
		defer lock.Close()
	}
	values, lang := load(home)
	keys := []string{}
	for k := range values {
		keys = append(keys, k)
	}
	sort.Strings(keys)
	for _, k := range keys {
		fmt.Printf("  %s = %v\n", k, values[k])
	}
	if lang != "" {
		fmt.Println("  Sprache =", lang)
	}
	fmt.Println("Nur diese Werte werden uebernommen. Keine Konten, VPNs, Pfade, Jobs oder weiteren Benutzer.")
	fmt.Println("Ziel: %LOCALAPPDATA%\\" + folder + "  |  Profil, Downloads und Sicherung")
	if mode == "--preview" {
		return 0
	}
	require(absent(target), "Das getrennte Profil existiert bereits. Keine Aenderung.")
	verifyApp()
	if !confirm("IMPORTIEREN") {
		fmt.Println("Abgebrochen. Keine Aenderung.")
		return 2
	}
	latest, code := load(home)
	require(bytes.Equal(encode(values), encode(latest)) && code == lang, "Quelle geaendert. Bitte Vorschau neu starten.")
	writeNew(parent, target, values, lang)
	fmt.Println("Import abgeschlossen. Das Original blieb unveraendert. Fuer den getrennten Start immer diesen Profilstarter verwenden.")
	if mode == "" && confirm("START") {
		launch(target, verifyApp(), mode)
	}
	return 0
}
func guarded() (rc int) {
	defer func() {
		if err := recover(); err != nil {
			rc = 1
			if msg, ok := err.(string); ok {
				fmt.Println("Stopp:", msg)
			} else {
				fmt.Println("Stopp: Pruefung fehlgeschlagen.")
			}
			if len(os.Args) == 1 {
				fmt.Println("Enter zum Schliessen.")
				input.Scan()
			}
		}
	}()
	return run()
}
func main() { os.Exit(guarded()) }
