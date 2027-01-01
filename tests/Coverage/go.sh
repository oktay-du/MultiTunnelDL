#!/usr/bin/env bash
set -euo pipefail
d=$1
mkdir "$d/go"
cp ../../src/JuicityUnderlay/{go.mod,go.sum,main.go} ../../tests/Coverage/protocol_test.go "$d/go/"
go -C "$d/go" mod verify
go -C "$d/go" vet -mod=readonly ./...
go -C "$d/go" test -mod=readonly -covermode=count -c -o "$d/check-go"
"$d/check-go" -test.v -test.coverprofile="$d/go.out"
