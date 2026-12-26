import { describe, expect, it } from 'vitest';
import { freeName, targetNameOf } from './guide';

describe('freeName', () => {
  it('keeps a free name and numbers a taken one', () => {
    expect(freeName('Photos', ['Documents'])).toBe('Photos');
    expect(freeName('Photos', ['photos', 'Photos 2'])).toBe('Photos 3');
  });
});

describe('targetNameOf', () => {
  it('leaves room for a number within the 64 characters of a name', () => {
    expect(targetNameOf(' U1.Example.net ')).toBe('u1.example.net');
    expect(freeName(targetNameOf('a'.repeat(80)), ['a'.repeat(60)])).toHaveLength(62);
  });
});
