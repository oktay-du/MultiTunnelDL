// juicity-underlay relays small UDP requests to one target through one Juicity session.
package main

import (
	"bufio"
	"context"
	"crypto/cipher"
	"crypto/rand"
	"crypto/sha1"
	"crypto/sha256"
	"crypto/subtle"
	"crypto/tls"
	"encoding/base64"
	"encoding/binary"
	"encoding/hex"
	"encoding/json"
	"errors"
	"io"
	"net"
	"net/netip"
	"os"
	"strconv"
	"strings"
	"time"

	"github.com/quic-go/quic-go"
	"golang.org/x/crypto/chacha20poly1305"
	"golang.org/x/crypto/hkdf"
)

type configuration struct {
	Server, ServerName, UUID, Password, Pin, Destination string
	Streaming                                            bool
}

type request struct {
	Packet      []byte
	Transaction *uint32
}

type response struct {
	Ready  bool   `json:"ready,omitempty"`
	Packet []byte `json:"packet"`
	Error  string `json:"error,omitempty"`
}

type channel struct {
	transport *quic.Transport
	upstream  *net.UDPAddr
	firstSalt []byte
	key       []byte
	stream    *quic.Stream
	target    []byte
}

func main() {
	if len(os.Args) != 1 {
		os.Exit(2)
	}
	if err := run(os.Stdin, os.Stdout); err != nil {
		// TLS errors may contain names and provider details. Do not emit them.
		_ = json.NewEncoder(os.Stdout).Encode(response{Error: "Juicity UDP connection failed."})
		os.Exit(1)
	}
}

func run(input io.Reader, output io.Writer) error {
	parser := bufio.NewScanner(input)
	parser.Buffer(make([]byte, 1024), 8192)
	if !parser.Scan() {
		return errors.New("missing config")
	}
	var config configuration
	if err := json.Unmarshal(parser.Bytes(), &config); err != nil {
		return err
	}
	route, closeRoute, err := connect(config)
	if err != nil {
		return err
	}
	defer closeRoute()
	out := json.NewEncoder(output)
	if err := out.Encode(response{Ready: true}); err != nil {
		return err
	}
	if config.Streaming {
		return relayDatagrams(route, parser, out)
	}

	for parser.Scan() {
		var cmd request
		if err := json.Unmarshal(parser.Bytes(), &cmd); err != nil || len(cmd.Packet) == 0 || len(cmd.Packet) > 1152 {
			return errors.New("invalid datagram")
		}
		received, err := route.exchange(cmd)
		if err != nil {
			// Close an unresponsive channel. A new operation may create a new session.
			return err
		}
		if err := out.Encode(response{Packet: received}); err != nil {
			return err
		}
	}
	return parser.Err()
}

func relayDatagrams(route *channel, parser *bufio.Scanner, out *json.Encoder) error {
	inputDone := make(chan error, 1)
	go func() {
		for parser.Scan() {
			var cmd request
			if err := json.Unmarshal(parser.Bytes(), &cmd); err != nil || len(cmd.Packet) > 1472 {
				inputDone <- errors.New("invalid datagram")
				return
			}
			packet := binary.BigEndian.AppendUint16(append([]byte(nil), route.target...), uint16(len(cmd.Packet)))
			packet = append(packet, cmd.Packet...)
			_, err := route.stream.Write(packet)
			if err != nil {
				inputDone <- err
				return
			}
		}
		inputDone <- parser.Err()
	}()
	outputDone := make(chan error, 1)
	go func() {
		for {
			packet, err := readStreamDatagram(route.stream)
			if err == nil {
				err = out.Encode(response{Packet: packet})
			}
			if err != nil {
				outputDone <- err
				return
			}
		}
	}()
	select {
	case err := <-inputDone:
		route.stream.CancelRead(0)
		<-outputDone
		return err
	case err := <-outputDone:
		return err
	}
}

func readStreamDatagram(stream io.Reader) ([]byte, error) {
	var kind [1]byte
	if _, err := io.ReadFull(stream, kind[:]); err != nil {
		return nil, err
	}
	var length int
	switch kind[0] {
	case 1:
		length = 4
	case 4:
		length = 16
	case 3:
		if _, err := io.ReadFull(stream, kind[:]); err != nil {
			return nil, err
		}
		length = int(kind[0])
	default:
		return nil, errors.New("invalid UDP stream address")
	}
	var header [259]byte
	if _, err := io.ReadFull(stream, header[:length+4]); err != nil {
		return nil, err
	}
	size := binary.BigEndian.Uint16(header[length+2 : length+4])
	if size > 1472 {
		return nil, errors.New("UDP stream datagram exceeds the size limit")
	}
	packet := make([]byte, size)
	_, err := io.ReadFull(stream, packet)
	return packet, err
}

func connect(config configuration) (*channel, func(), error) {
	endpoint, err := netip.ParseAddrPort(config.Server)
	if err != nil || endpoint.Port() == 0 || endpoint.Addr().Zone() != "" {
		return nil, nil, errors.New("server must be numeric")
	}
	destination, err := encodeTarget(config.Destination)
	if err != nil {
		return nil, nil, err
	}
	user, err := hex.DecodeString(strings.ReplaceAll(config.UUID, "-", ""))
	if err != nil || len(user) != 16 || len(config.Password) == 0 {
		return nil, nil, errors.New("invalid credentials")
	}
	tlsConfig, err := verification(config)
	if err != nil {
		return nil, nil, err
	}

	upstream := net.UDPAddrFromAddrPort(endpoint)
	network := "udp6"
	if endpoint.Addr().Is4() {
		network = "udp4"
	}
	socket, err := net.ListenUDP(network, nil)
	if err != nil {
		return nil, nil, err
	}
	transport := &quic.Transport{Conn: socket}
	closeRoute := func() {
		_ = transport.Close()
		_ = socket.Close()
	}
	success := false
	defer func() {
		if !success {
			closeRoute()
		}
	}()
	ctx, cancel := context.WithTimeout(context.Background(), 6*time.Second)
	defer cancel()
	quicConn, err := transport.Dial(ctx, upstream, tlsConfig, &quic.Config{
		HandshakeIdleTimeout: 5 * time.Second, MaxIdleTimeout: 15 * time.Second,
		KeepAlivePeriod: 4 * time.Second,
	})
	if err != nil {
		return nil, nil, err
	}
	tlsState := quicConn.ConnectionState().TLS
	token, err := tlsState.ExportKeyingMaterial(string(user), []byte(config.Password), 32)
	if err != nil {
		return nil, nil, err
	}
	auth, err := quicConn.OpenUniStreamSync(ctx)
	if err != nil {
		return nil, nil, err
	}
	_ = auth.SetWriteDeadline(time.Now().Add(2 * time.Second))
	firstSalt := make([]byte, 32)
	key := make([]byte, chacha20poly1305.KeySize)
	rand.Read(firstSalt[2:])
	rand.Read(key)
	// Juicity 0.5.0's receiver switches out of its buffered reader after Authenticate.
	// Deliver that record separately before writing the association on the same stream.
	message := []byte{0, 0}
	message = append(message, user...)
	message = append(message, token...)
	if _, err = auth.Write(message); err != nil {
		return nil, nil, err
	}
	if config.Streaming {
		// Use the bidirectional UDP stream for application payloads. The legacy
		// server treats the first raw underlay datagram as a NAT primer.
		if err = auth.Close(); err != nil {
			return nil, nil, err
		}
		stream, err := quicConn.OpenStreamSync(ctx)
		if err != nil {
			return nil, nil, err
		}
		if _, err = stream.Write(append([]byte{3}, destination...)); err != nil {
			return nil, nil, err
		}
		success = true
		return &channel{stream: stream, target: destination}, closeRoute, nil
	}
	delay := max(120*time.Millisecond, 3*quicConn.ConnectionStats().SmoothedRTT)
	timer := time.NewTimer(delay)
	defer timer.Stop()
	select {
	case <-ctx.Done():
		return nil, nil, ctx.Err()
	case <-quicConn.Context().Done():
		return nil, nil, errors.New("authentication failed")
	case <-timer.C:
	}
	association := append(append(append([]byte(nil), firstSalt...), key...), destination...)
	if _, err = auth.Write(association); err != nil {
		return nil, nil, err
	}
	// Subscribe before sending the first datagram to keep immediate loopback replies.
	startRead, stopRead := context.WithCancel(context.Background())
	stopRead()
	_, _, _ = transport.ReadNonQUICPacket(startRead, nil)
	// Keep the authentication stream open for the lifetime of the association.
	success = true
	return &channel{transport: transport, upstream: upstream, firstSalt: firstSalt, key: key}, closeRoute, nil
}

func verification(config configuration) (*tls.Config, error) {
	if config.ServerName == "" {
		return nil, errors.New("missing TLS server name")
	}
	tlsConfig := &tls.Config{
		MinVersion: tls.VersionTLS13, NextProtos: []string{"h3"}, ServerName: config.ServerName,
	}
	if config.Pin == "" {
		return tlsConfig, nil
	}
	var pin []byte
	for _, encoding := range []*base64.Encoding{base64.StdEncoding, base64.RawStdEncoding, base64.URLEncoding, base64.RawURLEncoding} {
		decoded, err := encoding.DecodeString(config.Pin)
		if err == nil && len(decoded) == sha256.Size {
			pin = decoded
			break
		}
	}
	if pin == nil {
		pin, _ = hex.DecodeString(config.Pin)
	}
	if len(pin) != sha256.Size {
		return nil, errors.New("invalid certificate pin")
	}
	// A trusted pin replaces PKI, including for self-signed provider certificates.
	tlsConfig.InsecureSkipVerify = true
	tlsConfig.VerifyConnection = func(state tls.ConnectionState) error {
		var chain []byte
		for _, cert := range state.PeerCertificates {
			hash := sha256.Sum256(cert.Raw)
			if chain == nil {
				chain = hash[:]
			} else {
				combined := sha256.Sum256(append(chain, hash[:]...))
				chain = combined[:]
			}
		}
		if subtle.ConstantTimeCompare(pin, chain) != 1 {
			return errors.New("certificate pin mismatch")
		}
		return nil
	}
	return tlsConfig, nil
}

func encodeTarget(target string) ([]byte, error) {
	host, portText, err := net.SplitHostPort(target)
	if err != nil {
		return nil, err
	}
	port, err := strconv.ParseUint(portText, 10, 16)
	if err != nil || port < 1 || len(host) == 0 || len(host) > 253 {
		return nil, errors.New("invalid UDP destination")
	}
	var address []byte
	if ip, err := netip.ParseAddr(host); err == nil && ip.Zone() == "" {
		ip = ip.Unmap()
		if ip.Is4() {
			address = []byte{1}
		} else {
			address = []byte{4}
		}
		address = append(address, ip.AsSlice()...)
	} else {
		for _, letter := range host {
			if !((letter >= 'a' && letter <= 'z') || (letter >= 'A' && letter <= 'Z') ||
				(letter >= '0' && letter <= '9') || letter == '-' || letter == '.') {
				return nil, errors.New("invalid destination hostname")
			}
		}
		address = append([]byte{3, byte(len(host))}, host...)
	}
	return binary.BigEndian.AppendUint16(address, uint16(port)), nil
}

func (c *channel) exchange(cmd request) ([]byte, error) {
	salt := c.firstSalt
	if salt == nil {
		salt = make([]byte, 32)
		rand.Read(salt[2:])
	}
	packet, err := seal(c.key, salt, cmd.Packet)
	if err != nil {
		return nil, err
	}
	// The initial salt identifies the association. Retry the same idempotent tracker request
	// if its first datagram arrived before the QUIC authentication stream.
	for attempt := range 3 {
		if _, err = c.transport.WriteTo(packet, c.upstream); err != nil {
			return nil, err
		}
		ctx, cancel := context.WithTimeout(context.Background(), time.Duration(attempt+1)*700*time.Millisecond)
		data, err := c.read(ctx, cmd.Transaction)
		cancel()
		if err == nil {
			c.firstSalt = nil
			return data, nil
		}
		if !errors.Is(err, context.DeadlineExceeded) {
			return nil, err
		}
	}
	return nil, errors.New("UDP response timeout")
}

func (c *channel) read(ctx context.Context, transaction *uint32) ([]byte, error) {
	packet := make([]byte, 2048)
	for {
		n, sender, err := c.transport.ReadNonQUICPacket(ctx, packet)
		if err != nil {
			return nil, err
		}
		remote, ok := sender.(*net.UDPAddr)
		if !ok || remote.AddrPort() != c.upstream.AddrPort() || n < 32+chacha20poly1305.Overhead {
			continue
		}
		data, err := open(c.key, packet[:n])
		if err != nil {
			continue
		}
		if transaction != nil && (len(data) < 8 || binary.BigEndian.Uint32(data[4:8]) != *transaction) {
			continue
		}
		return data, nil
	}
}

func seal(key, salt, message []byte) ([]byte, error) {
	cipher, err := packetCipher(key, salt)
	if err != nil {
		return nil, err
	}
	var nonce [chacha20poly1305.NonceSize]byte
	return cipher.Seal(append([]byte(nil), salt...), nonce[:], message, nil), nil
}

func open(key, packet []byte) ([]byte, error) {
	cipher, err := packetCipher(key, packet[:32])
	if err != nil {
		return nil, err
	}
	var nonce [chacha20poly1305.NonceSize]byte
	return cipher.Open(nil, nonce[:], packet[32:], nil)
}

func packetCipher(key, salt []byte) (cipher.AEAD, error) {
	var subkey [chacha20poly1305.KeySize]byte
	if _, err := io.ReadFull(hkdf.New(sha1.New, key, salt, []byte("juicity-reused-info")), subkey[:]); err != nil {
		return nil, err
	}
	return chacha20poly1305.New(subkey[:])
}
