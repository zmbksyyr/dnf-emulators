package gamewire

import "encoding/binary"

// ExitGameReplyValueDefault is the native reply-value word placed at bytes
// [1:5] of the accepted CMD3 response. The source frame layout is confirmed
// (ExitGameCn115.Success: 16B = [0]=1, [1:5]=u32 LE reply value, [5:16]=0),
// but the live configured value was not found in the readable source/package;
// 0 is the conservative placeholder permitted by the stage-3 execution card
// until a live capture confirms the non-zero configured word.
const ExitGameReplyValueDefault uint32 = 0

// ExitGameReply encodes the 16-byte CMD3 (exit game) success body.
// [0]=1, [1:5]=replyValue little-endian, [5:16]=0.
func ExitGameReply(replyValue uint32) []byte {
	body := make([]byte, 16)
	body[0] = 1
	binary.LittleEndian.PutUint32(body[1:5], replyValue)
	return body
}
