package main

import (
	"bytes"
	"os"
	"path/filepath"
	"testing"
)

func reject(t *testing.T, action func()) {
	t.Helper()
	defer func() {
		if recover() == nil {
			t.Fatal("expected rejection")
		}
	}()
	action()
}
func TestMalformed(t *testing.T) {
	for _, s := range []string{"null", "{}", `{"settings":{"parallel":-1}}`, `{"settings":{"parallel":33}}`, `{"settings":{"parallel":null}}`, `{"settings":{"parallel":"3"}}`, `{"settings":{"httpResume":"true"}}`, `{"settings":{"parallel":1,"Parallel":2}}`, `{"settings":{"parallel":1},"settings":{}}`, `{"settings":{"parallel":1}} {}`, `{"settings":{"fileCollision":"overwrite"}}`, `{"settings":{"httpConnections":9}}`, `{"settings":{"httpConnections":1.5}}`} {
		reject(t, func() { filter([]byte(s)) })
	}
}
func TestBoundaries(t *testing.T) {
	for k, r := range ranges {
		for _, n := range []int{r[0] - 1, r[0], r[1], r[1] + 1} {
			data := encode(map[string]any{"settings": map[string]int{k: n}})
			if n < r[0] || n > r[1] {
				reject(t, func() { filter(data) })
				continue
			}
			if filter(data)[k] != n {
				t.Fatal(k)
			}
		}
	}
}
func TestPrivateData(t *testing.T) {
	home := t.TempDir()
	input := map[string]any{
		"jobs": []string{"TEST-DENIED"}, "profiles": []string{"TEST-DENIED"}, "accounts": []string{"TEST-DENIED"},
		"settings": map[string]any{
			"parallel": 4, "fileCollision": "ask", "ftpResume": true,
			"StartAsAdministrator": true, "folder": "TEST-DENIED", "proxy": "TEST-DENIED",
			"unsafeRouting": true, "direct": true, "hostLimits": map[string]int{"TEST-DENIED": 1},
			"launcherVpnProfile": "TEST-DENIED", "httpDownloadHeaders": "TEST-DENIED", "cookies": "TEST-DENIED", "token": "TEST-DENIED",
			"torrentAutoSeedMinutes": 100, "crawlJobFolder": "TEST-DENIED", "corePath": "TEST-DENIED",
		}}
	original := protect(encode(input), true)
	save(filepath.Join(home, "state.bin"), original)
	save(filepath.Join(home, "ui-language.txt"), []byte("de"))
	save(filepath.Join(home, "other.dll"), []byte("TEST-DENIED"))
	values, lang := load(home)
	if len(values) != 3 || lang != "de" || values["parallel"] != 4 {
		t.Fatal("allow list")
	}
	dest := filepath.Join(home, "new")
	writeNew(home, dest, values, lang)
	for _, sub := range []string{"Profil", "Sicherung"} {
		dir := filepath.Join(dest, sub)
		fs, e := os.ReadDir(dir)
		if e != nil || len(fs) != 2 {
			t.Fatal("unexpected file")
		}
		data := protect(read(filepath.Join(dir, "state.bin"), 8192), false)
		if bytes.Contains(data, []byte("TEST-DENIED")) {
			t.Fatal("private string copied")
		}
		top := object(data)
		s := object(top["settings"])
		if len(top) != 2 || string(s["direct"]) != "false" || string(s["unsafeRouting"]) != "false" || string(s["requireApplicationVpn"]) != "true" || string(s["startAsAdministrator"]) != "false" || s["torrentAutoSeedMinutes"] != nil {
			t.Fatal("unsafe setting")
		}
		if nv, nl := load(dir); nl != lang || !bytes.Equal(encode(nv), encode(values)) {
			t.Fatal("verification")
		}
	}
	reject(t, func() { writeNew(home, dest, values, lang) })
	if !bytes.Equal(read(filepath.Join(home, "state.bin"), 1<<20), original) {
		t.Fatal("old state changed")
	}
}
func TestInvalidState(t *testing.T) {
	dir := t.TempDir()
	save(filepath.Join(dir, "state.bin"), []byte("invalid"))
	reject(t, func() { load(dir) })
}
func TestInvalidLanguage(t *testing.T) {
	dir := t.TempDir()
	save(filepath.Join(dir, "state.bin"), protect(encode(map[string]any{"settings": map[string]int{"parallel": 2}}), true))
	save(filepath.Join(dir, "ui-language.txt"), []byte("../bad"))
	reject(t, func() { load(dir) })
}
