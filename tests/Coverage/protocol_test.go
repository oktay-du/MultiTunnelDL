package main

import (
	"bytes"
	"encoding/binary"
	"strings"
	"testing"
)

func TestFrame(t *testing.T) {
	for _, target := range []struct {
		name string
		kind byte
	}{{"127.0.0.1:1", 1}, {"[::1]:65535", 4}, {"fixture.invalid:53", 3}, {"[::ffff:127.0.0.1]:53", 1}} {
		addr, err := encodeTarget(target.name)
		if err != nil || addr[0] != target.kind {
			t.Fatalf("wrong address for %s", target.name)
		}
		for _, length := range []int{0, 1, 1472, 1473} {
			header := binary.BigEndian.AppendUint16(addr, uint16(length))
			body := bytes.Repeat([]byte{77}, length)
			data := append(header, body...)
			b, err := readStreamDatagram(bytes.NewReader(data))
			if length > 1472 {
				if err == nil {
					t.Fatal("oversize accepted")
				}
				continue
			}
			if err != nil || !bytes.Equal(b, body) {
				t.Fatal("frame mismatch")
			}
			for i := 0; i < len(header); i++ {
				if _, err := readStreamDatagram(bytes.NewReader(data[:i])); err == nil {
					t.Fatal("short header accepted")
				}
			}
			if length > 0 {
				if _, err := readStreamDatagram(bytes.NewReader(data[:len(data)-1])); err == nil {
					t.Fatal("short payload accepted")
				}
			}
		}
	}
	if _, err := readStreamDatagram(bytes.NewReader([]byte{22})); err == nil {
		t.Fatal("unknown type")
	}
}

func TestInvalidInputs(t *testing.T) {
	for _, bad := range []string{"", ":80", "a:0", "a:65536", "a:!", "a b:1", strings.Repeat("a", 254) + ":1"} {
		if _, err := encodeTarget(bad); err == nil {
			t.Fatal("invalid target")
		}
	}
	for _, in := range []string{"", "{", strings.Repeat("x", 9000), "{}", `{"server":"127.0.0.1:0"}`, `{"server":"127.0.0.1:1","destination":"bad"}`, `{"server":"127.0.0.1:1","destination":"example.invalid:80"}`} {
		var output bytes.Buffer
		if err := run(strings.NewReader(in), &output); err == nil || output.Len() != 0 {
			t.Fatal("bad config acknowledged")
		}
	}
}
