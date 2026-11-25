// Generates go-call-object-keys.tsv: how Go encoding/json matches raw member names against the call-object keys.
// Regenerate from the repository root (Go 1.26.8; not built in CI):
//
//	go run scripts/fixtures/go-call-object-keys/main.go > test/EccentricWare.Web3.RPC.Tests/Strings/Fixtures/go-call-object-keys.tsv
package main

import (
	"bufio"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"math/rand/v2"
	"os"
	"reflect"
	"runtime"
	"strings"
)

type CallObject struct {
	From                 json.RawMessage `json:"from"`
	To                   json.RawMessage `json:"to"`
	Gas                  json.RawMessage `json:"gas"`
	GasPrice             json.RawMessage `json:"gasPrice"`
	MaxFeePerGas         json.RawMessage `json:"maxFeePerGas"`
	MaxPriorityFeePerGas json.RawMessage `json:"maxPriorityFeePerGas"`
	MaxFeePerBlobGas     json.RawMessage `json:"maxFeePerBlobGas"`
	Value                json.RawMessage `json:"value"`
	Nonce                json.RawMessage `json:"nonce"`
	Data                 json.RawMessage `json:"data"`
	Input                json.RawMessage `json:"input"`
	AccessList           json.RawMessage `json:"accessList"`
	ChainID              json.RawMessage `json:"chainId"`
	BlobVersionedHashes  json.RawMessage `json:"blobVersionedHashes"`
	Blobs                json.RawMessage `json:"blobs"`
	Commitments          json.RawMessage `json:"commitments"`
	Proofs               json.RawMessage `json:"proofs"`
	AuthorizationList    json.RawMessage `json:"authorizationList"`
	Type                 json.RawMessage `json:"type"`
}

const seed = 20261125

var decoys = []rune{0x0131, 0x0130, 0x00E9, 0x00C9, 0x041A, 0xFF33, 0xFF4B, 0x00DF, 0x1E9B, 0x0307, 0x212B, 0x00C5, 0x01C5, 0x0053 + 0x20, '`', '@', '[', '{', '^', '~', '_', ' '}

func flip(r *rand.Rand, s string) string {
	b := []byte(s)
	for i, c := range b {
		if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z')) && r.IntN(2) == 0 {
			b[i] = c ^ 0x20
		}
	}
	return string(b)
}

func foldRunes(r *rand.Rand, s string) string {
	var sb strings.Builder
	for _, c := range s {
		switch {
		case (c == 's' || c == 'S') && r.IntN(2) == 0:
			sb.WriteRune(0x017F)
		case (c == 'k' || c == 'K') && r.IntN(2) == 0:
			sb.WriteRune(0x212A)
		default:
			sb.WriteRune(c)
		}
	}
	return sb.String()
}

func esc(r *rand.Rand, c rune) string {
	s := fmt.Sprintf("\\u%04x", c)
	if r.IntN(2) == 0 {
		s = "\\u" + strings.ToUpper(s[2:])
	}
	return s
}

func escape(r *rand.Rand, s string) string {
	var sb strings.Builder
	for _, c := range s {
		if r.IntN(5) < 2 {
			sb.WriteString(esc(r, c))
		} else {
			sb.WriteRune(c)
		}
	}
	return sb.String()
}

func decoy(r *rand.Rand, tag string) string {
	rs := []rune(flip(r, tag))
	d := decoys[r.IntN(len(decoys))]
	i := r.IntN(len(rs))
	switch r.IntN(6) {
	case 0:
		rs[i] = d
	case 1:
		rs = append(rs[:i], append([]rune{d}, rs[i:]...)...)
	case 2:
		if len(rs) > 1 {
			rs = append(rs[:i], rs[i+1:]...)
		}
	case 3:
		rs = append(rs, d)
	case 4:
		rs = append([]rune{d}, rs...)
	default:
		rs = append(rs[:i+1], rs[i:]...)
	}
	s := string(rs)
	if r.IntN(3) == 0 {
		s = escape(r, s)
	}
	return s
}

func surrogate(r *rand.Rand, tag string) string {
	bad := []string{"\\uD800", "\\uDC00", "\\uDC00\\uD800", "\\udbff", "\\uD83Dx", "\\uD800\\u0041"}
	i := r.IntN(len(tag) + 1)
	return tag[:i] + bad[r.IntN(len(bad))] + tag[i:]
}

func badEscape(r *rand.Rand, tag string) string {
	bad := []string{"\\x", "\\U0041", "\\u12G4", "\\a", "\\u00"}
	i := r.IntN(len(tag) + 1)
	return tag[:i] + bad[r.IntN(len(bad))] + tag[i:]
}

func main() {
	t := reflect.TypeOf(CallObject{})
	var tags []string
	for i := 0; i < t.NumField(); i++ {
		tags = append(tags, t.Field(i).Tag.Get("json"))
	}

	r := rand.New(rand.NewPCG(seed, 1))
	seen := map[string]bool{}
	var keys []string
	add := func(k string) {
		if !seen[k] {
			seen[k] = true
			keys = append(keys, k)
		}
	}
	for _, tag := range tags {
		add(tag)
		add(strings.ToUpper(tag))
		for n := 0; n < 30; n++ {
			add(flip(r, tag))
		}
		for n := 0; n < 40; n++ {
			add(foldRunes(r, flip(r, tag)))
		}
		for n := 0; n < 50; n++ {
			add(escape(r, foldRunes(r, flip(r, tag))))
		}
		for n := 0; n < 50; n++ {
			add(decoy(r, tag))
		}
		for n := 0; n < 6; n++ {
			add(surrogate(r, tag))
		}
		for n := 0; n < 4; n++ {
			add(badEscape(r, tag))
		}
	}

	w := bufio.NewWriter(os.Stdout)
	defer w.Flush()
	fmt.Fprintf(w, "# Go encoding/json key matching against the Appendix B call-object keys. Generated data: do not edit.\n")
	fmt.Fprintf(w, "# Generator: scripts/fixtures/go-call-object-keys/main.go, run with Go %s from the repository root:\n", runtime.Version())
	fmt.Fprintf(w, "#   go run scripts/fixtures/go-call-object-keys/main.go > test/EccentricWare.Web3.RPC.Tests/Strings/Fixtures/go-call-object-keys.tsv\n")
	fmt.Fprintf(w, "# It decodes {\"<raw>\":1} into a struct whose\n")
	fmt.Fprintf(w, "# json.RawMessage fields carry the 19 call-object tags, and decodes \"<raw>\" into a string. Keys come from\n")
	fmt.Fprintf(w, "# math/rand/v2 PCG(%d, 1): ASCII case flips, U+017F and U+212A substitutions, \\uXXXX escapes, decoys\n", seed)
	fmt.Fprintf(w, "# (U+0131, U+0130, accented, Cyrillic, fullwidth, combining, ASCII bytes that differ by 0x20), lone surrogates and invalid escapes.\n")
	fmt.Fprintf(w, "# Columns (tab-separated): raw key bytes in hex | outcome: exact, fold, none or syntax | matched tag | Go-decoded key in hex.\n")
	fmt.Fprintf(w, "# Go replaces lone surrogates with U+FFFD (EFBFBD); the library rejects them with InvalidEscape instead.\n")
	for _, k := range keys {
		var dec string
		if err := json.Unmarshal([]byte(`"`+k+`"`), &dec); err != nil {
			fmt.Fprintf(w, "%s\tsyntax\t\t\n", hex.EncodeToString([]byte(k)))
			continue
		}
		var obj CallObject
		if err := json.Unmarshal([]byte(`{"`+k+`":1}`), &obj); err != nil {
			panic(err)
		}
		v := reflect.ValueOf(obj)
		matched := ""
		for i := 0; i < v.NumField(); i++ {
			if v.Field(i).Len() > 0 {
				if matched != "" {
					panic("two fields matched")
				}
				matched = tags[i]
			}
		}
		outcome := "none"
		if matched != "" {
			if dec == matched {
				outcome = "exact"
			} else {
				outcome = "fold"
			}
		}
		fmt.Fprintf(w, "%s\t%s\t%s\t%s\n", hex.EncodeToString([]byte(k)), outcome, matched, hex.EncodeToString([]byte(dec)))
	}
}
