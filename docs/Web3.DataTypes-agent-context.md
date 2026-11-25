# EccentricWare.Web3.DataTypes: agent context

Allocation-minimal immutable value types for EVM and Solana primitives on .NET 10 / C# 14, plus a strict RLP codec, a strict Solidity ABI codec and EVM transaction adapters. Read this before opening source files; open a file only to change it or to check behaviour this page does not state.

## Repo map

| Path | Contents |
| --- | --- |
| `EccentricWare.Web3.DataTypes/` | Library (net10.0, nullable, only dependency `Microsoft.EntityFrameworkCore`). `InternalsVisibleTo` the test project. |
| `  *.cs` (root) | Core value types, namespace `EccentricWare.Web3.DataTypes` |
| `  Rlp/` | `.Rlp`: RLP reader, writer, encoder, typed adapters |
| `  ABI/`, `ABI/Schema/`, `ABI/Internal/` | `.ABI`: ABI views, writers, schema compiler; internals |
| `  ABI/EvmAdapters/` | `.ABI.EvmAdapters`: transaction envelope, EIP-7702, resolver, nested-call walker |
| `  JsonConverters/`, `ValueConverters/`, `Comparers/`, `Utils/` | `System.Text.Json` converters, EF Core converters, comparers, helpers |
| `Eccentricware.Web3.DataTypes.Test/` | MSTest 4; one folder per type/area (`ABI/`, `Rlp/`, `Address/`, `UInt256/`, ...). Differential tests against Nethereum; EF tests on SQLite. |
| `EccentricWare.Web3.DataTypes.Benchmarks/` | BenchmarkDotNet suites (own README) |
| `docs/` | Detail docs (below); `docs/specs/` holds the RLP and ABI design specifications |

`Directory.Build.props`: `TreatWarningsAsErrors` everywhere; `-p:RlpCheckedArithmetic=true` compiles the library with checked arithmetic.

```bash
dotnet build EccentricWare.Web3.DataTypes.slnx -c Release
dotnet test Eccentricware.Web3.DataTypes.Test -c Release --blame-hang-timeout 10m
dotnet test Eccentricware.Web3.DataTypes.Test -c Release --filter "FullyQualifiedName~Rlp"   # one area
# Checked-arithmetic CI job (force rebuild when switching; the env var makes CheckedArithmeticBuildGuardTests catch a stale unchecked build).
# Use "Tests.ABI", not "ABI": the latter also matches an Address test that is not checked-clean.
dotnet build Eccentricware.Web3.DataTypes.Test -c Release --no-incremental -p:RlpCheckedArithmetic=true
RLP_EXPECT_CHECKED_BUILD=1 dotnet test Eccentricware.Web3.DataTypes.Test -c Release --no-build -p:RlpCheckedArithmetic=true --filter "FullyQualifiedName~Rlp"
RLP_EXPECT_CHECKED_BUILD=1 dotnet test Eccentricware.Web3.DataTypes.Test -c Release --no-build -p:RlpCheckedArithmetic=true --filter "FullyQualifiedName~Tests.ABI|FullyQualifiedName~CheckedArithmeticBuildGuardTests"
# Scalar-fallback CI job (run after any SIMD change):
DOTNET_EnableAVX2=0 dotnet test Eccentricware.Web3.DataTypes.Test -c Release
DOTNET_EnableHWIntrinsic=0 dotnet test Eccentricware.Web3.DataTypes.Test -c Release
dotnet run -c Release --project EccentricWare.Web3.DataTypes.Benchmarks -- --filter "*SignatureBenchmarks*"
```

## Detail docs (open only when needed)

| Doc | Open when |
| --- | --- |
| `README.md` | Usage samples; JSON/EF converter behaviour and storage layouts; formatting rules |
| `docs/rlp-api.md` | Full RLP member contracts and status order |
| `docs/rlp-wire-format.md` | RLP canonical encoding rules |
| `docs/rlp-security.md` | RLP threat model, limits, buffer stability |
| `docs/rlp-integration.md` | Decoding EVM transactions with RLP |
| `docs/rlp-performance.md` | RLP measurements and rejected optimisations |
| `docs/abi-api.md` | Full ABI member contracts and status order |
| `docs/abi-wire-format.md` | ABI canonical layout rules |
| `docs/abi-security.md` | ABI threat model |
| `docs/abi-integration.md` | RLP-to-ABI pipeline, resolver, walker, EIP-7702, signing policy |
| `docs/abi-conformance.md` | Spec-to-test conformance matrix |
| `docs/abi-design-notes.md` | Numbered decisions where the spec is open or contradictory |
| `docs/abi-performance.md` | ABI measurements |

## Notation

- `ROS<T>` = `ReadOnlySpan<T>`. `a|b` = one overload per alternative. `[x]` = optional parameter. `$` = static.
- `..` = the remaining parameters as in the first member of the same line or family. `path` (ABI) = `scoped ROS<int> path`; bare `value` = a parameter of the type the method names (e.g. `TryWriteHash32(this ref RLPWriter, Hash32 value)`).
- `[STD]`: `IEquatable<T>`, `IComparable<T>`, `IComparable`; `Equals(T)`, `Equals(object?)`, `GetHashCode()`, `CompareTo(T|object?)`, operators `== != < > <= >=`.
- `[FMT]`: `ToString()`, `ToString(string? format, IFormatProvider? formatProvider)`, `TryFormat(Span<char>|Span<byte> utf8, out int written, ROS<char> format = default, IFormatProvider? = null)`. The `ToString` provider defaults to `null` on Hash32, FunctionSelector, InstructionDiscriminator, HexBytes and Signature only; uint256, int256, Address and HexBigInteger need it passed. Hex formats are `""`/`0x` (default, lowercase), `0X` (uppercase digits, prefix stays `0x`), `x`, `X`; other formats throw `FormatException` (exception: `Address.TryFormat` returns false).
- `[PARSE]`: `ISpanParsable<T>`: `$Parse(string|ROS<char>, IFormatProvider?)`, `$TryParse(string?|ROS<char>, IFormatProvider?, out T)`.
- `Try*` methods never throw on malformed input. RLP members return `RLPStatus`. ABI members return `bool` plus `out ABIStatus`, except `ABISchemaCompiler`/`*Definition.TryParse` (`out ABISchemaError`) and `ABICallData.TryTranslateArgumentRange` (bare `bool`). Treat anything other than `Success` as failure.

## Overview

```mermaid
classDiagram
  %% Value types used as fields and adapter outputs throughout
  class CoreTypes {
    uint256, int256, Hash32, Address, Signature
    FunctionSelector, InstructionDiscriminator, HexBytes, HexBigInteger
  }
  %% One JSON and one EF converter per core type
  class Converters {
    JsonConverters
    ValueConverters
    Comparers
  }
  %% Validated RLP views and the canonical writer
  class Rlp {
    RLPData, RLPWriter, RLPEncoder
    RLPTypedExtensions
  }
  %% Schema compiler, validated views, writers
  class Abi {
    ABISchemaCompiler, ABIData, ABICallData
    ABIWriter, ABICallEncoder, ABIMeasurer, ABITypedExtensions
  }
  %% Transaction envelope to policy-checked call tree
  class EvmAdapters {
    RLPCalldataAdapter, EvmAuthorizationProcessor
    ContractFunctionResolver, NestedCallWalker
  }
  Converters ..> CoreTypes : serialise
  Rlp ..> CoreTypes : typed get/write
  Abi ..> CoreTypes : typed get/write
  EvmAdapters ..> Rlp : decode envelope
  EvmAdapters ..> Abi : decode calldata
```

Pipeline: `RLPCalldataAdapter.TryRead` -> `EvmTransactionView` -> (EIP-7702) `EvmAuthorizationProcessor.TryProcess` -> `NestedCallWalker.TryWalk` (uses `ContractFunctionResolver` + `ABICallData.TryDecode` + your `INestedCallHost`).

## Core value types (`EccentricWare.Web3.DataTypes`)

```csharp
// 256-bit unsigned integer, 4 x ulong limbs (u0 least significant); checked arithmetic, allocation-free parse/format.
readonly struct uint256  [STD] [FMT: also d/D decimal; default 0x minimal hex] [PARSE]
  // Statics and nested constants.
  $Zero, $One, $MaxValue; $Evm.WeiPerEther, $Evm.WeiPerGwei; $Solana.LamportsPerSol
  // Construct from limbs, halves, or 0..32 big-endian bytes (left-padded).
  uint256(ulong) | (ulong u0, ulong u1, ulong u2, ulong u3) | (UInt128 low, UInt128 high) | (ROS<byte> bigEndian)
  // From 0..32 little-endian bytes.
  $uint256 FromLittleEndian(ROS<byte>)
  // Properties.
  IsZero, IsOne, FitsInUlong, FitsInUInt128, Low128, High128, Low64; internal U0..U3
  // 32-byte writes / arrays; minimal big-endian bytes ({0} for zero).
  void WriteBigEndian|WriteLittleEndian(Span<byte> dest32); byte[] ToBigEndianBytes|ToLittleEndianBytes|ToMinimalBigEndianBytes()
  // Significant byte count (0 for zero).
  int GetByteCount()
  // Checked + - * / % ++ --; unary - wraps; bitwise & | ^ ~; << >> (count >= 256 gives 0, negative throws).
  operators + - * / % ++ -- & | ^ ~ << >>
  // Wrapping (mod 2^256) variants.
  $uint256 AddUnchecked|SubtractUnchecked|MultiplyUnchecked(uint256, uint256)
  // Quotient and remainder.
  $(uint256 Quotient, uint256 Remainder) DivRem(uint256 dividend, uint256 divisor)
  // Multiply by ulong; false on overflow.
  bool TryMultiply(ulong factor, out uint256 result)
  // Divide by ulong with ulong remainder.
  uint256 DivRem(ulong divisor, out ulong remainder)
  // 10^exponent for 0..19.
  $ulong Pow10U64(int exponent)
  // Bit counts.
  int LeadingZeroCount() | TrailingZeroCount() | PopCount()
  // Conversions: implicit from ulong/uint/int/long (negative throws)/UInt128; explicit to ulong/UInt128 (throws if too big);
  // implicit to BigInteger and HexBigInteger; explicit from BigInteger/HexBigInteger.
  BigInteger ToBigInteger()
  // Parse 0x hex (<= 64 digits; "0x" is zero) or decimal; UTF-8 accepts surrounding quotes.
  $uint256 Parse(ROS<char>|string|ROS<byte> utf8); $bool TryParse(ROS<char>|string?|ROS<byte>, out uint256)
  // Decimal only.
  $uint256 ParseDecimal(ROS<char>); $bool TryParseDecimal(ROS<char>, out uint256)
  // 64-digit unprefixed hex; decimal string; minimal 0x hex.
  string ToFullHexString() | ToDecimalString() | ToEvmHex()
  // ABI word helpers.
  byte[] ToAbiEncoded(); $uint256 FromAbiEncoded(ROS<byte> data32)

// 256-bit two's-complement signed integer; same layout as uint256; checked arithmetic. / truncates and % takes the dividend's
// sign (as SDIV/SMOD), but divide by zero throws DivideByZeroException and MinValue / -1 throws OverflowException (EVM returns 0).
readonly struct int256  [STD] [FMT: default d/D signed decimal; negative hex is full 64-digit two's complement] [PARSE]
  // Statics.
  $Zero, $One, $MinusOne, $MinValue, $MaxValue
  // From long, limbs (little-endian order), or 0..32 big-endian two's-complement bytes (sign-extended).
  int256(long) | (ulong u0, ulong u1, ulong u2, ulong u3) | (ROS<byte> bigEndianTwosComplement)
  // Properties.
  IsZero, IsNegative, Sign; internal U0..U3
  // 32-byte writes / arrays.
  void WriteBigEndian|WriteLittleEndian(Span<byte> dest32); byte[] ToBigEndianBytes|ToLittleEndianBytes()
  // Checked + - * / % and unary -; bitwise & | ^ ~; << logical, >> arithmetic.
  operators + - * / % & | ^ ~ << >>
  // Wrapping variants.
  $int256 AddUnchecked|SubtractUnchecked(int256, int256); $int256 NegateUnchecked(int256)
  // Conversions: implicit from long; explicit to long; implicit to BigInteger; explicit from BigInteger.
  BigInteger ToBigInteger()
  // Parse signed decimal or 0x hex (64 digits = raw two's complement; shorter = positive magnitude; "-0x.." negates).
  $int256 Parse(string|ROS<char>); $bool TryParse(ROS<byte> utf8, out int256)
  // Signed decimal only.
  $bool TryParseDecimal(string?|ROS<char>, out int256)

// 32-byte hash (Keccak, tx hash, Solana hash) as 4 big-endian-ordered ulong limbs; lexicographic order.
readonly struct Hash32  [STD] [FMT] [PARSE: hex only]
  // Statics.
  $Zero; const ByteLength = 32, HexLength = 64
  // From limbs (u0 most significant) or exactly 32 big-endian bytes.
  Hash32(ulong u0, ulong u1, ulong u2, ulong u3) | (ROS<byte> bigEndian32)
  // From 32 little-endian bytes.
  $Hash32 FromLittleEndian(ROS<byte>)
  // Byte output.
  void WriteBigEndian|WriteLittleEndian(Span<byte> dest32); byte[] ToBigEndianBytes|ToLittleEndianBytes()
  bool IsZero
  // Hex parse (64 digits, optional 0x).
  $Hash32 Parse(ROS<char>|string|ROS<byte> utf8); $bool TryParse(ROS<char>|string?, out Hash32); $bool TryParseHexUtf8(ROS<byte>, out Hash32)
  // Canonical Base58 (Solana) and standard/URL-safe Base64.
  $Hash32 ParseBase58|ParseBase64(ROS<byte> utf8); $bool TryParseBase58|TryParseBase64(ROS<byte> utf8, out Hash32)
  // Unknown source: 0x hex, 64-digit hex, Base58, then padded Base64 only.
  $bool TryParseAuto(ROS<byte> utf8, out Hash32)
  // SIMD scans.
  $int IndexOf(ROS<Hash32> haystack, Hash32 needle); $int CountEquals(ROS<Hash32>, Hash32)
  // Conversions.
  explicit operator Hash32(byte[]); uint256 ToUInt256(); $Hash32 FromUInt256(uint256)

// EVM (20-byte) or Solana (32-byte) address; Type byte orders EVM before Solana.
readonly struct Address  [STD] [FMT: EVM 0x/0X/x/X/c|C (EIP-55); Solana always Base58] [PARSE]
  // Constants and statics.
  const EvmByteLength = 20, SolanaByteLength = 32, EvmHexLength = 40, MaxBase58Length = 44; $ZeroEvm, $ZeroSolana
  // Properties.
  AddressType Type; int ByteLength; bool IsZero
  // From raw bytes.
  $Address FromEvmBytes(ROS<byte> evm20); $Address FromSolanaBytes(ROS<byte> pubkey32)
  // 20 or 32 wire bytes.
  void WriteBytes(Span<byte>); byte[] ToBytes()
  // Parse EVM hex (0x optional; unprefixed text of >= seven '1' and no '0' is read as Base58) or Solana Base58.
  $Address Parse(ROS<char>|string|ROS<byte> utf8); $bool TryParse(ROS<char>|string?|ROS<byte>, out Address)
  // EIP-55 mixed-case hex.
  string ToChecksumString()

// EVM (r||s||v, 65 bytes) or Solana (64 bytes) signature.
readonly struct Signature  [STD] [FMT: hex] [PARSE]
  // Constants and statics.
  const EvmByteLength = 65, SolanaByteLength = 64, EvmHexLength = 130, SolanaHexLength = 128, SolanaMaxBase58Length = 96, SolanaMaxBase58EncodedLength = 88
  $Zero (= ZeroEvm), $ZeroEvm, $ZeroSolana
  // Properties (R/S are the two 32-byte halves; V is the EVM parity byte, 0 for Solana).
  SignatureType Type; int ByteLength, HexLength; bool IsZero; byte V; Hash32 R, S
  // Construct.
  $Signature FromEvmComponents(ROS<byte> r32, ROS<byte> s32, byte v); $Signature FromEvmBytes(ROS<byte> sig65); $Signature FromSolanaBytes(ROS<byte> sig64)
  // Byte output.
  void WriteBytes(Span<byte>); byte[] ToBytes(); void WriteR|WriteS(Span<byte> dest32)
  // Parse hex (130 digits = EVM, 128 = Solana) or Solana Base58; a 0x prefix means hex only.
  $Signature Parse(ROS<char>|ROS<byte> utf8); $bool TryParse(ROS<char>|ROS<byte>, out Signature)
  // Solana Base58 output (throws / false for EVM).
  string ToBase58String(); bool TryFormatBase58(Span<char>|Span<byte> utf8, out int written)

// 4-byte EVM function selector stored as a big-endian uint.
readonly struct FunctionSelector  [STD] [FMT] [PARSE]
  // Constants, statics, ERC constants ($Erc20.Transfer/Approve/TransferFrom/BalanceOf/Allowance/TotalSupply; $Erc721.SafeTransferFrom/SafeTransferFromWithData/OwnerOf/TokenUri).
  const ByteLength = 4, HexLength = 8; $Zero
  // Construct from value, >= 4 big-endian bytes, or four bytes.
  FunctionSelector(uint) | (ROS<byte> bytes) | (byte b0, byte b1, byte b2, byte b3)
  // Properties.
  uint Value; int AsInt32; bool IsZero
  // Write 4 big-endian bytes.
  void WriteBytes(Span<byte>)
  // From AsInt32 round-trip.
  $FunctionSelector FromInt32(int)
  // First 4 bytes of decoded calldata.
  $FunctionSelector FromCalldata(ROS<byte>); $bool TryFromCalldata(ROS<byte>, out FunctionSelector)
  // Keccak-256 of the signature text, first 4 bytes.
  $FunctionSelector FromSignature(string|ROS<char>|ROS<byte> utf8)
  // Exactly 8 hex digits, optional 0x.
  $FunctionSelector Parse(ROS<char>|ROS<byte>|string); $bool TryParse(ROS<byte>|ROS<char>|string?, out FunctionSelector)
  // First 8 hex digits of a calldata hex string.
  $bool TryParseFromCalldataHexUtf8(ROS<byte>, out FunctionSelector)
  // Sorted-span binary search and SIMD contains.
  $bool IsInSortedAllowList(ROS<FunctionSelector> sorted, FunctionSelector); $int BinarySearchSorted(ROS<FunctionSelector>, FunctionSelector); $bool ContainsSimd(ROS<FunctionSelector>, FunctionSelector)
  // Explicit conversions to/from uint, to int.
  explicit operator FunctionSelector(uint); explicit operator uint|int(FunctionSelector)

// 8-byte Solana instruction discriminator (Anchor-style) stored as a big-endian ulong.
readonly struct InstructionDiscriminator  [STD] [FMT] [PARSE]
  const ByteLength = 8, HexLength = 16; $Zero
  // From value or >= 8 big-endian bytes.
  InstructionDiscriminator(ulong) | (ROS<byte> bytes)
  // Properties.
  ulong Value; bool IsZero; long AsInt64
  // Inverse of AsInt64.
  $InstructionDiscriminator FromInt64(long)
  // Write 8 big-endian bytes.
  void WriteBytes(Span<byte>)
  // First 8 bytes of instruction data.
  $InstructionDiscriminator FromInstructionData(ROS<byte>); $bool TryFromInstructionData(ROS<byte>, out InstructionDiscriminator)
  // Exactly 16 hex digits, optional 0x.
  $InstructionDiscriminator Parse(ROS<char>|ROS<byte>|string); $bool TryParse(ROS<char>|ROS<byte>|string?, out InstructionDiscriminator)

// Immutable variable-length bytes (calldata, event data); owns a byte[] (null = empty).
readonly struct HexBytes  [STD] [FMT]  (no ISpanParsable)
  $Empty
  // Defensive copy.
  HexBytes(byte[]) | (ROS<byte>)
  // Wrap without copying; caller guarantees immutability.
  $HexBytes FromArrayUnsafe(byte[]?)
  // Properties and indexer.
  int Length, HexLength; bool IsEmpty; ROS<byte> Span; ReadOnlyMemory<byte> Memory; byte this[int]
  // Zero-copy views.
  ROS<byte> SliceSpan(int start[, int length])
  // Copy out without throwing.
  bool TryCopyTo(Span<byte>, out int written)
  // Allocating operations.
  byte[] ToArray(); HexBytes Slice(int start[, int length]); $HexBytes Concat(HexBytes, HexBytes); operator +
  // Hex parse (optional 0x, optional surrounding quotes, odd length left-padded; empty is valid).
  $HexBytes Parse(ROS<char>|string); $bool TryParse(ROS<char>|ROS<byte> utf8, out HexBytes)
  // Conversions: implicit from byte[]/ROS<byte> (copy); implicit to ROS<byte>/ReadOnlyMemory<byte>.
  // EVM helpers: selector, params after selector, right-pad to 32-byte multiple.
  bool TryGetFunctionSelector(out FunctionSelector); ROS<byte> GetCalldataParamsSpan(); HexBytes PadToWord()

// Arbitrary-size signed integer over BigInteger for JSON-RPC quantities ("0x1a", "-0x1").
readonly struct HexBigInteger  [STD] [FMT: also d/D; minimal hex] [PARSE: hex only, length UNBOUNDED; use TryParseUtf8 for untrusted input]
  const DefaultMaxHexDigits = 4096; $Zero, $One, $MinusOne
  HexBigInteger(BigInteger) | (long) | (ulong) | (ROS<byte> bigEndian, bool isUnsigned)
  // Properties.
  BigInteger Value; int Sign; bool IsZero, IsNegative; int MagnitudeByteCount
  // Implicit to/from BigInteger; throws if negative or > 256 bits.
  uint256 ToUInt256()
  // Bounded UTF-8 token parse (quoted or not; "null" is zero).
  $bool TryParseUtf8(ROS<byte>, out HexBigInteger, int maxHexDigits = 4096); $HexBigInteger ParseUtf8(ROS<byte>, int maxHexDigits = 4096)

enum AddressType { Evm, Solana }   enum SignatureType { Evm, Solana }
```

## RLP (`EccentricWare.Web3.DataTypes.Rlp`)

```csharp
// Validated read-only view of one RLP item in a caller buffer; only from TryDecodeComplete or traversal; default is invalid.
readonly ref struct RLPData
  // Properties (ranges are document-relative).
  bool IsValid; RLPKind Kind; ROS<byte> Encoded, Payload; RLPRange EncodedRange, PayloadRange; int EncodedLength, PayloadLength
  // Validate the whole document as exactly one canonical item within limits.
  $RLPStatus TryDecodeComplete(ROS<byte> input, scoped in RLPDecodeLimits, out RLPData document, out RLPError error)
  // Enumerate direct children of a list.
  RLPStatus TryGetChildren(out RLPChildEnumerator)
  // Index direct children into caller storage for O(1) positional access.
  RLPStatus TryIndexDirectChildren(Span<RLPRange> workspace, out RLPChildrenIndex, out int requiredCount)
  // Canonical unsigned integer of <= 8 bytes (empty = 0).
  RLPStatus TryGetUInt64(out ulong)
  // Copy the exact encoded item (no overlap).
  RLPStatus TryCopyEncodedTo(Span<byte>, out int written)

// Enumerator over a list's direct children.
ref struct RLPChildEnumerator  { RLPData Current; bool MoveNext() }
// Positional index built by TryIndexDirectChildren.
readonly ref struct RLPChildrenIndex  { bool IsValid; int Count; RLPStatus TryGetAt(int ordinal, out RLPData child) }

// Framed writer for one canonical item; lists announce exact payload length; every Try* is atomic. Pass by ref, never copy.
ref struct RLPWriter
  // listEndWorkspace length = max list depth.
  RLPWriter(Span<byte> destination, Span<int> listEndWorkspace)
  // Open a list whose children total exactly encodedChildrenLength bytes.
  RLPStatus TryBeginList(int encodedChildrenLength)
  // Close the innermost list (exact byte count required).
  RLPStatus TryEndList()
  // Byte string; unsigned integer; minimal big-endian magnitude (leading 00 rejected).
  RLPStatus TryWriteByteString(scoped ROS<byte>) | TryWriteUInt64(ulong) | TryWriteUnsignedMagnitude(scoped ROS<byte>)
  // Copy a validated item verbatim.
  RLPStatus TryWriteEncoded(in RLPData)
  // Finish: written = encoded length.
  RLPStatus TryComplete(out int written)
  // internal: TryWriteUInt256Limbs(in uint256), TryReserveShortByteString(int, out Span<byte>)

// Stateless single-item encoder and size calculator.
static class RLPEncoder
  // Encoded sizes.
  $RLPStatus TryGetByteStringLength(ROS<byte>, out int) | TryGetUnsignedMagnitudeLength(ROS<byte>, out int) | TryGetListLength(int childrenLength, out int); $int GetUInt64EncodedLength(ulong)
  // Write one item.
  $RLPStatus TryWriteByteString(ROS<byte>, Span<byte>, out int) | TryWriteUInt64(ulong, Span<byte>, out int) | TryWriteUnsignedMagnitude(ROS<byte>, Span<byte>, out int)

// Typed read/write adapters over RLPData/RLPWriter for library value types.
static partial class RLPTypedExtensions
  const AddressEncodedLength = 21, Hash32EncodedLength = 33
  // Canonical integer up to 32 bytes; exactly 32 bytes; exactly 20 bytes (EVM); empty-or-20 (contract creation); exactly 4 bytes.
  $RLPStatus TryGetUInt256(this in RLPData, out uint256) | TryGetHash32(.., out Hash32) | TryGetAddress(.., out Address) | TryGetOptionalAddress(.., out Address, out bool isEmpty) | TryGetFunctionSelector(.., out FunctionSelector)
  // Typed-tx signature (yParity 0/1) and legacy signature (v = 27/28 or EIP-155; returns chain id).
  $RLPStatus TryGetEvmYParitySignature(in RLPData yParity, in RLPData r, in RLPData s, out Signature) | TryGetEvmLegacySignature(in RLPData v, in RLPData r, in RLPData s, out Signature, out ulong? chainId)
  // Encoded sizes.
  $int GetUInt256EncodedLength(uint256); $RLPStatus TryGetEvmLegacyVEncodedLength(byte yParity|in Signature, ulong? chainId, out int)
  // Writer adapters.
  $RLPStatus TryWriteUInt256|TryWriteHash32|TryWriteAddress(this ref RLPWriter, value)
  $RLPStatus TryWriteEvmYParity(this ref RLPWriter, byte yParity|in Signature) | TryWriteEvmLegacyV(this ref RLPWriter, byte yParity|in Signature, ulong? chainId)

// Decode budgets; Default = 1 MiB, depth 32, 8,192 items; HardMaxListDepth = 64.
readonly record struct RLPDecodeLimits(int MaxEncodedBytes, int MaxListDepth, int MaxItems)  { $Default; bool IsValid }
readonly record struct RLPError(RLPStatus Status, int Offset)
readonly record struct RLPRange(int Offset, int Length)
enum RLPKind; enum RLPStatus
```

## ABI (`EccentricWare.Web3.DataTypes.ABI`)

```csharp
// Compiles trusted type text or definitions into immutable schemas (allocates; do it at startup).
static class ABISchemaCompiler
  // Selector is computed from the canonical signature, e.g. "transfer(address,uint256)".
  $bool TryCompileFunctionSignature(string signature, in ABICompileLimits, out ABIFunctionSchema?, out ABISchemaError)
  $bool TryCompileFunction(string name, ABITupleDefinition arguments, in ABICompileLimits, out ABIFunctionSchema?, out ABISchemaError)
  // Argument tuple without a selector.
  $bool TryCompileArguments(ABITupleDefinition, in ABICompileLimits, out ABISchema?, out ABISchemaError)

// Compiled argument-tuple schema (opaque nodes).
sealed class ABISchema  { string CanonicalType; int ArgumentCount; bool IsDynamic }
// Compiled function: name, canonical signature, selector, input schema.
sealed class ABIFunctionSchema  { string Name, CanonicalSignature; uint Selector; FunctionSelector FunctionSelector; ABISchema InputSchema }

// Builder/parse model for one ABI type.
sealed class ABITypeDefinition
  ABITypeKind Kind; int Width, Scale, Length; ABITypeDefinition? Element; ABITupleDefinition? TupleDefinition
  $Address, $Bool, $Function, $Bytes, $String
  $ABITypeDefinition UInt|Int(int bits) | FixedBytes(int length) | Fixed|UFixed(int bits, int scale) | Tuple(ABITupleDefinition) | FixedArray(ABITypeDefinition, int length) | DynamicArray(ABITypeDefinition)
  $bool TryParse(string? text, out ABITypeDefinition?, out ABISchemaError)
// Ordered tuple components.
sealed class ABITupleDefinition
  ABITupleDefinition() | (params ABITypeDefinition[]); int Count; ABITypeDefinition this[int]; ABITupleDefinition Add(ABITypeDefinition)
  $bool TryParse(string? text, out ABITupleDefinition?, out ABISchemaError)

// Validated read-only view of an argument tuple; paths are int[] component/element indices; default is invalid.
readonly ref struct ABIData
  bool IsValid; ROS<byte> EncodedBytes; ABISchema? Schema
  // Strict canonical validation of the whole document (no selector).
  $bool TryDecodeComplete(ROS<byte> encodedArguments, ABISchema, scoped in ABIDecodeLimits, out ABIData, out ABIStatus[, out ABIError])
  // Field head/value ranges and kind; array element count.
  bool TryLocate(scoped ROS<int> path, out ABIFieldLocation, out ABIStatus); bool TryGetArrayLength(scoped ROS<int> path, out int, out ABIStatus)
  // Raw 32-byte word of a scale-free elementary field.
  bool TryGetWord(path, out ROS<byte> word, out ABIStatus)
  // Narrow integer reads (ValueOutOfRange if it does not fit 64 bits).
  bool TryGetUInt64(path, out ulong, out ABIStatus) | TryGetInt64(path, out long, out ABIStatus)
  // Full-width integer words.
  bool TryGetUInt256Word|TryGetInt256Word(path, out ROS<byte> word32, out ABIStatus)
  // Elementary reads.
  bool TryGetAddress(path, out ROS<byte> address20, out ABIStatus) | TryGetBool(path, out bool, ..) | TryGetFixedBytes(path, out ROS<byte>, ..) | TryGetFunction(path, out ROS<byte> address20, out uint selector, ..)
  // bytes/string payload (raw), and string payload after strict UTF-8 check.
  bool TryGetBytePayload|TryGetStringUtf8Validated(path, out ROS<byte>, out ABIRange payloadRange, out ABIStatus)
  // fixed/ufixed word plus decimal scale.
  bool TryGetSignedScaledWord|TryGetUnsignedScaledWord(path, out ROS<byte> word32, out byte scale, out ABIStatus)
  // Compare 32-byte words.
  $bool TryCompareUnsigned256|TryCompareSigned256(ROS<byte> left, ROS<byte> right, out int comparison, out ABIStatus)

// Validated function call: selector checked against the schema, then arguments validated as ABIData.
readonly ref struct ABICallData
  bool IsValid; uint Selector; FunctionSelector FunctionSelector; ROS<byte> EncodedCall; ABIData Arguments
  $bool TryDecode(ROS<byte> callBytes, ABIFunctionSchema, scoped in ABIDecodeLimits, out ABICallData, out ABIStatus[, out ABIError])
  // Argument-relative range -> call-relative range (+4); bounds check only.
  bool TryTranslateArgumentRange(ABIRange argumentRange, out ABIRange callRange)

// Schema-driven canonical encoder into caller buffers; faults permanently on first failure. Pass by ref.
ref struct ABIWriter
  $bool TryBegin(ABISchema, Span<byte> destination, Span<ABIWriteFrame> scratch, scoped in ABIEncodeLimits, out ABIWriter, out ABIStatus)
  // Values in schema order.
  bool TryWriteUInt64(ulong, out ABIStatus) | TryWriteInt64(long, ..) | TryWriteUInt256Word|TryWriteInt256Word(scoped ROS<byte> word32, ..)
  bool TryWriteAddress(scoped ROS<byte> address20, ..) | TryWriteBool(bool, ..) | TryWriteFixedBytes(scoped ROS<byte>, ..) | TryWriteFunction(scoped ROS<byte> address20, uint selector, ..)
  bool TryWriteBytes(scoped ROS<byte>, ..) | TryWriteStringUtf8(scoped ROS<byte>, ..) | TryWriteSignedScaledWord|TryWriteUnsignedScaledWord(scoped ROS<byte> word32, ..)
  // Containers.
  bool TryBeginTuple(out ABIStatus) | TryBeginFixedArray(out ABIStatus) | TryBeginDynamicArray(int elementCount, out ABIStatus) | TryEndContainer(out ABIStatus)
  // Finish; publish destination[..bytesWritten] only after success.
  bool TryFinish(out int bytesWritten, out ABIStatus)
// Same members as ABIWriter, prefixed by the schema's 4-byte selector; TryFinish(out int callBytesWritten, ..).
ref struct ABICallEncoder  { $bool TryBegin(ABIFunctionSchema, Span<byte> destination, Span<ABIWriteFrame>, scoped in ABIEncodeLimits, out ABICallEncoder, out ABIStatus); ...ABIWriter members }
// Same members as ABIWriter without a destination: computes the exact encoded length (first pass of two).
ref struct ABIMeasurer  { $bool TryBegin(ABISchema, Span<ABIMeasureFrame> scratch, scoped in ABIEncodeLimits, out ABIMeasurer, out ABIStatus); ...; bool TryFinish(out int encodedLength, out ABIStatus) }

// Library value-type adapters over the span API (same statuses and budgets).
static class ABITypedExtensions
  $bool TryGetUInt256(this in ABIData, path, out uint256, out ABIStatus) | TryGetInt256(.., out int256, ..) | TryGetAddress(.., out Address, ..) | TryGetBytes32(.., out Hash32, ..) | TryGetBytes4(.., out FunctionSelector, ..) | TryGetFunction(.., out Address target, out FunctionSelector, ..)
  // For each of `this ref ABIWriter|ABICallEncoder|ABIMeasurer`:
  $bool TryWriteUInt256(uint256, ..) | TryWriteInt256(int256, ..) | TryWriteAddress(Address, ..) | TryWriteBytes32(Hash32, ..) | TryWriteBytes4(FunctionSelector, ..) | TryWriteFunction(Address target, FunctionSelector, ..)

// Budgets (HardMaxValueDepth = 32 / HardMaxSchemaDepth = 32); each has $Default and IsValid; default(..) is invalid.
readonly record struct ABIDecodeLimits(int MaxEncodedBytes, int MaxValueDepth, int MaxArrayElements, int MaxVisitedValues, int MaxWorkUnits)
readonly record struct ABIEncodeLimits(int MaxEncodedBytes, int MaxValueDepth, int MaxArrayElements, int MaxWrittenValues, int MaxWorkUnits)
readonly record struct ABICompileLimits(int MaxSchemaNodes, int MaxSchemaDepth, int MaxFixedArrayElements, int MaxTupleElements, int MaxStaticEncodedBytes)
// Diagnostics and ranges.
readonly record struct ABIError(ABIStatus Status, int DocumentOffset, int SchemaNode)
readonly record struct ABISchemaError(ABIStatus Status, ABISchemaErrorReason Reason, string Path, int TextPosition)  { $None }
readonly record struct ABIRange(int Offset, int Length)
readonly record struct ABIFieldLocation(ABIRange HeadRange, ABIRange ValueRange, ABITypeKind Kind)
// Opaque caller-allocated scratch frames (one per open container).
struct ABIWriteFrame; struct ABIMeasureFrame
enum ABIStatus; enum ABITypeKind; enum ABISchemaErrorReason
```

## EVM adapters (`EccentricWare.Web3.DataTypes.ABI.EvmAdapters`)

```csharp
// Validates an EVM transaction envelope (legacy, 2930, 1559, 4844, 7702) and exposes its calldata as an unchanged span.
static class RLPCalldataAdapter
  $bool TryRead(ROS<byte> envelope, EvmTransactionForm form, scoped in RLPDecodeLimits, out EvmTransactionView, out EvmTransactionStatus)

// Read view of one validated transaction (borrows the envelope).
readonly ref struct EvmTransactionView
  bool IsValid; EvmTransactionType Type; EvmTransactionForm Form; EvmTransactionKind Kind; ulong? ChainId; ulong Nonce; Address To; uint256 Value
  ROS<byte> Data; ABIRange DataRange; int AuthorizationCount
  // Data only when Kind == FunctionCall.
  bool TryGetFunctionCalldata(out ROS<byte> calldata)
  // Calldata-relative range -> envelope-relative range.
  bool TryMapCalldataRange(ABIRange calldataRange, out ABIRange envelopeRange)

// Applies an EIP-7702 authorization list: recovers each authority via the host and records its outcome.
static class EvmAuthorizationProcessor
  $bool TryProcess<THost>(scoped in EvmTransactionView, Address sender, ref THost host, Span<EvmAuthorization> destination, out int written, out EvmAuthorizationStatus) where THost : IEvmAuthorizationHost, allows ref struct
// Host-supplied signature recovery and pinned account state.
interface IEvmAuthorizationHost
  EvmAuthorityRecovery RecoverAuthority(in Hash32 signingHash, byte yParity, in uint256 r, in uint256 s, out Address authority)
  bool TryGetNonce(ulong chainId, in Address account, out ulong nonce)
  bool TryGetCode(ulong chainId, in Address account, out EvmAccountCode code)
// One processed authorization tuple and its outcome.
readonly struct EvmAuthorization
  int Index; uint256 ChainId; Address DelegateAddress; ulong Nonce; byte YParity; uint256 R, S
  Address Authority; EvmAuthorizationOutcome Outcome; ulong AuthorityNonce; bool IsPending, IsRecovered, ClearsDelegation
// Code state of an account: unknown, empty, contract (identity hash) or EIP-7702 delegated.
readonly struct EvmAccountCode
  $Empty; EvmCodeKind Kind; Hash32 Identity; Address Delegate
  $EvmAccountCode Contract(in Hash32 identity) | DelegatedTo(Address delegateAddress)

// Immutable registry: (chain, contract, code identity, selector) -> exactly one ExecutionDescriptor.
sealed class ContractFunctionResolver
  int Count
  bool TryResolve(ulong chainId, in Address contract, in Hash32 codeIdentity, FunctionSelector, out ExecutionDescriptor?, out ContractResolutionStatus)
// Collects registrations; duplicates make the selector Ambiguous.
sealed class ContractFunctionResolverBuilder
  ContractFunctionResolverBuilder Add(ulong chainId, Address contract, Hash32 codeIdentity, ExecutionDescriptor)
  ContractFunctionResolver Build()

// Trusted description of a function: no nested calls, undescribed (walk refuses), or nested-call rules.
sealed class ExecutionDescriptor
  ABIFunctionSchema Function; ExecutionKind Kind; ROS<NestedCallRule> Rules
  $ExecutionDescriptor NoNestedCalls(ABIFunctionSchema) | Undescribed(ABIFunctionSchema)
  $bool TryCreateNested(ABIFunctionSchema, ROS<NestedCallRule>, out ExecutionDescriptor?, out ExecutionDescriptorError, out int ruleIndex)
// Where a nested call's target, calldata, value and operation live in the parent's arguments; EachElement (-1) iterates an array.
sealed class NestedCallRule
  const EachElement = -1
  $NestedCallRule DelegateCallToSelf(ROS<int> calldataPath) | Call(ROS<int> targetPath, ROS<int> calldataPath) | CallWithValue(targetPath, calldataPath, ROS<int> valuePath) | CallOrDelegateCall(targetPath, calldataPath, valuePath, ROS<int> operationPath)
  ROS<int> CalldataPath, TargetPath, ValuePath, OperationPath; bool TargetsSelf, HasValuePath, HasOperationPath; NestedCallMode Mode

// Depth-first walk of a transaction's call and its declared nested calls; fails closed. Thread-safe.
sealed class NestedCallWalker
  NestedCallWalker(ContractFunctionResolver, NestedCallLimits, ABIDecodeLimits)
  // From an envelope (refuses EIP-7702, non-function-call kinds and a missing chain id, i.e. pre-EIP-155 legacy);
  // from an envelope with processed EIP-7702 authorizations; or from explicit root context.
  bool TryWalk<THost>(scoped in EvmTransactionView, Address sender, ref THost, out NestedCallWalkResult)
  bool TryWalk<THost>(scoped in EvmTransactionView, Address sender, ROS<EvmAuthorization> authorizations, ref THost, out NestedCallWalkResult)
  bool TryWalk<THost>(ulong chainId, Address sender, Address to, uint256 value, ROS<byte> calldata, ref THost, out NestedCallWalkResult)
    where THost : INestedCallHost, allows ref struct
// Host-supplied code state and policy decision per call.
interface INestedCallHost
  bool TryGetCode(ulong chainId, in Address account, out EvmAccountCode code)
  bool Allows(in NestedCall nestedCall, scoped in ABICallData calldata)
// One resolved call as seen by the host.
readonly struct NestedCall
  int Index, ParentIndex, Depth; ulong ChainId; NestedCallMode Mode; Address TargetAddress, CodeAddress, ContextAddress, Sender; bool IsDelegated, TransfersValue
  uint256 Value; Hash32 CodeIdentity; ExecutionDescriptor Descriptor; ABIFunctionSchema Function; ABIRange CalldataRange
// Walk budgets (HardMaxDepth = 16) and result.
readonly record struct NestedCallLimits(int MaxCalls, int MaxDepth)  { $Default; bool IsValid }
readonly record struct NestedCallWalkResult(NestedCallStatus Status, int CallCount, ABIStatus DecodeStatus, ABIRange FailedCalldataRange)

enum EvmTransactionType, EvmTransactionForm, EvmTransactionKind, EvmTransactionStatus, EvmAuthorizationOutcome, EvmAuthorizationStatus,
     EvmAuthorityRecovery, EvmCodeKind, ContractResolutionStatus, ExecutionKind, NestedCallMode, ExecutionDescriptorError, NestedCallStatus
```

## JSON converters (`.JsonConverters`)

Each core type carries `[JsonConverter]`, so registration is optional. Every converter is a `sealed class XJsonConverter : JsonConverter<X>` overriding `Read`, `ReadAsPropertyName`, `Write`, `WriteAsPropertyName`.

```csharp
// One per type: Address, FunctionSelector, HexBigInteger, InstructionDiscriminator, Int256 (int256), UInt256 (uint256).
sealed class AddressJsonConverter | FunctionSelectorJsonConverter | HexBigIntegerJsonConverter | InstructionDiscriminatorJsonConverter | Int256JsonConverter | UInt256JsonConverter
// Hash32: reads hex, Base58, padded Base64; writes hex with or without 0x.
sealed class Hash32JsonConverter(bool writeWith0xPrefix = true)  { bool WriteWith0xPrefix }
// HexBytes: escaped-token cap (default 32 MiB, max 256 MiB); dictionary keys capped at 4,096 bytes.
sealed class HexBytesJsonConverter(int maxEscapedTokenBytes = DefaultMaxEscapedTokenBytes)  { const DefaultMaxEscapedTokenBytes, MaxConfigurableEscapedTokenBytes, MaxDictionaryKeyBytes; int MaxEscapedTokenBytes }
// Signature: hex by default; Solana as Base58 when opted in.
sealed class SignatureJsonConverter(bool writeSolanaAsBase58 = false)  { bool WriteSolanaAsBase58 }
```

## EF Core value converters (`.ValueConverters`)

Each has a parameterless constructor and `(ConverterMappingHints? mappingHints)`. Fixed-width ones declare a size hint and sort like the value.

```csharp
// 32 bytes big-endian.
sealed class Hash32ValueConverter : ValueConverter<Hash32, byte[]>  { const StorageSize = 32 }
sealed class UInt256BytesValueConverter : ValueConverter<uint256, byte[]>  { const StorageSize = 32 }
// 32 bytes, two's complement with the sign bit inverted.
sealed class Int256BytesValueConverter : ValueConverter<int256, byte[]>  { const StorageSize = 32 }
// Type byte + 20 or 32 bytes.
sealed class AddressValueConverter : ValueConverter<Address, byte[]>  { const MaxPayloadLength = 33; $byte[] AddressToBytes(Address); $Address BytesToAddress(byte[]) }
// 66 bytes: type, payload, v.
sealed class SignatureValueConverter : ValueConverter<Signature, byte[]>  { const StorageSize = 66 }
// 4 / 8 bytes big-endian.
sealed class FunctionSelectorBinaryValueConverter : ValueConverter<FunctionSelector, byte[]>  { const StorageSize = 4; $DefaultHints }
sealed class InstructionDiscriminatorBinaryValueConverter : ValueConverter<InstructionDiscriminator, byte[]>  { const StorageSize = 8; $DefaultHints }
// int / long, value minus 2^31 / 2^63 (offset binary).
sealed class FunctionSelectorValueConverter : ValueConverter<FunctionSelector, int>
sealed class InstructionDiscriminatorValueConverter : ValueConverter<InstructionDiscriminator, long>
// Variable-length signed big-endian; equality only (does not sort).
sealed class HexBigIntegerToBytesConverter : ValueConverter<HexBigInteger, byte[]>  { $Default }
// Variable-length binary (no copy) / 0x hex text.
sealed class HexBytesValueConverter : ValueConverter<HexBytes, byte[]>
sealed class HexBytesStringValueConverter : ValueConverter<HexBytes, string>
```

## Comparers (`.Comparers`) and public utils (`.Utils`)

```csharp
// Equality and ordering comparers; static `in` overloads avoid copies.
sealed class UInt256Comparer : IEqualityComparer<uint256>, IComparer<uint256>  { $Instance; Equals, GetHashCode, Compare; $bool Equals(in, in); $int Compare(in, in) }
sealed class Int256Comparer  : IEqualityComparer<int256>,  IComparer<int256>   { same shape }

// Keccak-256 (Ethereum variant, not SHA3-256).
static class Keccak256  { $void ComputeHash(ROS<byte> input, Span<byte> hash32) }
// SIMD scans over uint256 spans.
static class UInt256BulkSimd  { $int IndexOf|CountEquals(ROS<uint256>, in uint256); $int FindAllEquals(ROS<uint256>, in uint256, Span<int> indices); $bool Contains(ROS<uint256>, in uint256) }
// Compiled hash set for large address rule packs, and bulk membership.
sealed class AddressSet  { $AddressSet Build(ROS<Address>, double loadFactor = 0.72); int Count; bool Contains(in Address) }
static class AddressBulkMatcher  { $bool ContainsLinear(ROS<Address>, Address); $int Match(AddressSet, ROS<Address> probes, Span<int> matchedProbeIndices) }

// Low-level parsing/formatting primitives shared by the types (public, but treat as implementation detail).
static class ByteUtils
  // Whitespace, prefix, sign, quotes.
  TrimAsciiWhitespace(ROS<char>), TrimAsciiWhitespaceUtf8(ROS<byte>), TrimWhitespace(ROS<char>), AsSpanSafe(this string?)
  TryTrimHexPrefix(ROS<char>, out ..), TryTrimHexPrefixUtf8(ROS<byte>, out ..), TryTrimLeadingSign|TryTrimLeadingSignUtf8(.., out bool isNegative, out ..)
  UnquoteJsonStringUtf8(ROS<byte>), TryUnquoteJsonUtf8(ROS<byte>, out ..), TryNormaliseHexTokenUtf8(ROS<byte>, out bool isNull, out bool isNegative, out ROS<byte> digits)
  // Hex digits; fixed-width parse (8 = uint, 16 = ulong, 2 = byte); variable-width parse.
  HexBytesLower, HexBytesUpper; ParseHexNibble(char), ParseHexNibbleUtf8(byte); IsAllHexChars(ROS<char>), IsAllHexUtf8(ROS<byte>)
  TryParseHexByteUtf8Fixed2|TryParseHexByteCharsFixed2(.., out byte); TryParseHexUInt32Utf8Fixed8|TryParseHexUInt32CharsFixed8|TryParseHexUInt32Utf8(.., out uint)
  TryParseHexUInt64Utf8Fixed16|TryParseHexUInt64CharsFixed16|TryParseHexUInt64Utf8Variable|TryParseHexUInt64CharsVariable(.., out ulong); ParseHexUInt64CharsVariable(ROS<char>)
  // Fixed-width hex write (Utf8 variants take a ROS<byte> alphabet, except WriteHexUInt32Utf8Fixed8 which takes bool uppercase).
  WriteHexByteCharsFixed2|WriteHexByteUtf8Fixed2; WriteHexUInt32CharsFixed8|WriteHexUInt32Utf8Fixed8; WriteHexUInt64(Span<char>, ulong, bool uppercase)|WriteHexUInt64Utf8; WriteHexUInt64CharsFixed16|WriteHexUInt64Utf8Fixed16
  // Variable-length hex <-> bytes.
  GetHexDecodedByteCount(int digits, bool allowOddLength); TryDecodeHexChars|TryDecodeHexUtf8(.., Span<byte>, out int, bool allowOddLength); TryEncodeHexChars|TryEncodeHexUtf8(ROS<byte>, .., bool uppercase)
  TryWriteHexMinimalUtf8(ROS<byte> magnitude, bool write0xPrefix, bool uppercase, Span<byte>, out int); GetMaxHexUtf8LengthFromMagnitudeByteCount(int, bool includeSign, bool include0xPrefix)
  // 256-bit limb parsing and arithmetic (u0 least significant unless named Msb).
  TryParseUInt256HexUtf8|TryParseUInt256HexChars|TryParseUInt256DecimalUtf8|TryParseUInt256DecimalChars(.., out ulong u0, u1, u2, u3)
  NegateTwosComplement256(u0..u3, out r0..r3); CountLeadingZeroBytes256BigEndian(u0Msb..u3Lsb); TryParseBigIntegerHexUnsignedUtf8(ROS<byte>, int maxHexDigits, out BigInteger); Pow10U64(int); GetByteCount(ulong)
  // Base58 / Base64.
  TryDecodeBase58To32(ROS<byte>, Span<byte>); TryDecodeBase58To64(ROS<byte>, Span<byte>)|TryDecodeBase58To64Chars(ROS<char>, Span<byte>)
  TryDecodeBase58ToUInt256BigEndian(ROS<byte>, out u0Msb..u3Lsb); EncodeBase58UInt256BigEndianToUtf8(u0Msb..u3Lsb, Span<byte>); TryDecodeBase64Utf8(ROS<byte>, Span<byte>, out int)
  // Raw memory.
  AsReadOnlyBytes<T>(in T), ReadVector256(ROS<byte>), SampleUInt64LittleEndian(ROS<byte>, int)
```

## Internal types (one line each; visible to the test project)

```csharp
// RLP
RLPValidator          // $TryValidate(ROS<byte>, in RLPDecodeLimits, out RLPHeader root, out RLPError): iterative whole-document validation, depth-bucketed frame buffers.
RLPHeaderReader       // $TryRead(ROS<byte> doc, int itemStart, int containerEnd, out RLPHeader) -> RLPHeaderStatus; single source of prefix-reading rules; $ToError(..).
RLPHeader             // (Kind, PayloadStart, PayloadLength, ItemEnd) of one parsed header.
RLPHeaderStatus       // Header read outcome: Valid, Incomplete, NonCanonicalLength, NonCanonicalSingleByte, LengthOverflow.
RLPHeaderWriter       // Single source of writing rules: HeaderLength, ByteStringSize, ListSize, UInt64Size, WriteHeader/WriteListHeader, WriteByteString, WriteUInt64.
RLPCheckedArithmeticProbe // Proves whether the library was compiled with checked arithmetic (test guard).
// ABI
ABIValidator          // $TryValidate(ROS<byte>, ABISchema?, maxBytes, maxDepth, maxArray, maxVisited, maxWork, out ABIError): strict canonical validation.
ABIEncoder            // Engine behind ABIWriter/ABICallEncoder/ABIMeasurer ($TryBegin(.., bool writes, Span<ABIEncodeFrame>, ..)); state lives in scratch frames.
ABILocator            // $TryLocate<TCounter>(schema, doc, path, ref counter, out ABILocated); $TryGetPayload; $TryGetCount: O(depth) field location.
ABILocated            // Result of a locate: schema node id plus head and value offsets/lengths.
IABILocateCounter, ABINoLocateCounter // Optional step meter for TryLocate; the no-op struct is used by ABIData.
ABITypeParser         // $TryParseType / TryParseTuple / TryParseFunctionSignature: ABI type text -> definitions.
ABIWord, ABIWordRun   // 32-byte word load/padding checks; vectorised bulk word-range validation (masks per kind/width).
ABISchemaNode, ABITupleChild, ABISelector // Compiled schema node array; tuple child table; function-name validation.
ABIEncodeFrame, ABIValidationFrame       // Frame layouts behind ABIWriteFrame / the validator stack.
EvmAuthorizationTuple, Secp256k1Bounds   // EIP-7702 tuple read + signing hash; secp256k1 r/s range and low-s checks.
// Utils
UInt256Math           // MultiplyLow, TryMultiply, TryMultiplyAdd, DivRem (256/64 and Knuth D 256/256), 128/64 division.
UInt256Formatting     // FormatHex/FormatDecimal into stack buffers, CreateString.
AsciiBuffer80, CharBuffer80, Bytes32, Chunks5 // Fixed-size inline-array stack buffers used by the formatters.
HexCodec              // Branch-free fixed 8/16-digit hex encode/decode (FunctionSelector, InstructionDiscriminator, ByteUtils).
HexFormat             // $Parse(format, out includePrefix, out uppercase): shared ""/0x/0X/x/X rules; throws FormatException otherwise.
Base58Decoder, Base58Encoder // Limb-based Base58 for 32/64-byte values.
Hash256, HashSeed     // Per-process-seeded hash of four limbs; random odd multipliers/keys for GetHashCode.
ItemScan32, LimbReader // AVX2 32-byte item scans (Hash32, UInt256BulkSimd); padded big-/little-endian limb reads.
ThrowHelper           // Cold-path throw helpers.
JsonStringTokens      // ReadUnescaped<T>: shared fast/slow path for string tokens with raw-length cap.
ConverterHints        // Merge(defaults, callerHints) for EF mapping hints.
```
