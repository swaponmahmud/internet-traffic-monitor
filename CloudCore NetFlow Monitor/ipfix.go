package main

import (
	"encoding/binary"
	"errors"
	"net/netip"
	"time"
)

var be = binary.BigEndian
var badFrame = errors.New("invalid IPFIX message")

type stream struct {
	port   uint16
	domain uint32
}
type templateKey struct {
	stream
	id uint16
}
type field struct{ pos, size int }
type layout struct {
	size                                   int
	src4, dst4, src6, dst6, in, out, bytes field
	expires                                int64
}
type flow struct {
	src, dst netip.Addr
	in, out  uint32
	bytes    uint64
}
type decoder struct {
	templates            map[templateKey]layout
	unknown, unsupported int64
}

func (d *decoder) readTemplates(s stream, b []byte, now int64) error {
	for len(b) >= 4 {
		id, n := be.Uint16(b), int(be.Uint16(b[2:]))
		b = b[4:]
		if id < 256 || n > 256 {
			return badFrame
		}
		k := templateKey{s, id}
		if n == 0 {
			delete(d.templates, k)
			continue
		}
		t := layout{expires: now + 3600}
		for range n {
			if len(b) < 4 {
				return badFrame
			}
			code, w := be.Uint16(b), int(be.Uint16(b[2:]))
			b = b[4:]
			if w == 0 || w == 65535 || t.size+w > 65535 {
				return badFrame
			}
			f := field{t.size, w}
			t.size += w
			if code&0x8000 != 0 {
				if len(b) < 4 {
					return badFrame
				}
				b = b[4:]
				continue
			}
			switch code {
			case 1:
				t.bytes = f
			case 10:
				t.in = f
			case 14:
				t.out = f
			case 8:
				t.src4 = f
			case 12:
				t.dst4 = f
			case 27:
				t.src6 = f
			case 28:
				t.dst6 = f
			}
		}
		if len(d.templates) >= 128 {
			for key, old := range d.templates {
				if old.expires < now {
					delete(d.templates, key)
				}
			}
			if _, exists := d.templates[k]; !exists && len(d.templates) >= 128 {
				return badFrame
			}
		}
		d.templates[k] = t
	}
	return nil
}
func (f field) value(r []byte) uint64 {
	var v uint64
	for _, b := range r[f.pos : f.pos+f.size] {
		v = v<<8 | uint64(b)
	}
	return v
}
func (f field) addr(r []byte) netip.Addr {
	v, _ := netip.AddrFromSlice(r[f.pos : f.pos+f.size])
	return v.Unmap()
}

// Accept fixed-width IPFIX templates from one explicitly allowed router.
// Templates belong to the UDP session and observation domain, never just an ID.
func (d *decoder) decode(packet []byte, port uint16, now time.Time, emit func(flow)) error {
	if len(packet) < 16 || be.Uint16(packet) != 10 || int(be.Uint16(packet[2:])) != len(packet) {
		return badFrame
	}
	if d.templates == nil {
		d.templates = make(map[templateKey]layout)
	}
	s := stream{port, be.Uint32(packet[12:])}
	for b := packet[16:]; len(b) > 0; {
		if len(b) < 4 {
			return badFrame
		}
		id, n := be.Uint16(b), int(be.Uint16(b[2:]))
		if n < 4 || n > len(b) {
			return badFrame
		}
		data := b[4:n]
		b = b[n:]
		if id == 2 {
			if err := d.readTemplates(s, data, now.Unix()); err != nil {
				return err
			}
			continue
		}
		if id < 256 {
			continue
		}
		t, ok := d.templates[templateKey{s, id}]
		if !ok || t.expires < now.Unix() {
			d.unknown++
			continue
		}
		if t.bytes.size < 1 || t.bytes.size > 8 || t.in.size == 0 || t.in.size > 4 || t.out.size == 0 || t.out.size > 4 || !((t.src4.size == 4 && t.dst4.size == 4) || (t.src6.size == 16 && t.dst6.size == 16)) {
			d.unsupported++
			continue
		}
		if len(data)%t.size > 3 {
			return badFrame
		}
		for len(data) >= t.size {
			row := data[:t.size]
			data = data[t.size:]
			src, dst := t.src4.addr(row), t.dst4.addr(row)
			if !src.IsValid() || src.IsUnspecified() || !dst.IsValid() || dst.IsUnspecified() {
				src, dst = t.src6.addr(row), t.dst6.addr(row)
			}
			size := t.bytes.value(row)
			if !src.IsValid() || !dst.IsValid() || size == 0 || size > 1<<55 {
				continue
			}
			emit(flow{src, dst, uint32(t.in.value(row)), uint32(t.out.value(row)), size})
		}
	}
	return nil
}
