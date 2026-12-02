import { invitationPath } from './navigation';

const origin = 'https://meet.example.test';
const key = 'AbCdEfGhIjKlMnOpQrSt_g';

describe('invitationPath', () => {
  it.each([
    [`${origin}/conference/${key}`, `/conference/${key}`],
    [`  ${origin}/conference/${key}/  `, `/conference/${key}`],
    [`/conference/${key}`, `/conference/${key}`],
    [key, `/conference/${key}`],
  ])('accepts %s', (input, expected) => {
    expect(invitationPath(input, origin)).toBe(expected);
  });

  it.each([
    '',
    `https://evil.example/conference/${key}`,
    `http://meet.example.test/conference/${key}`,
    `${origin}/conference/short`,
    `${origin}/other`,
    'not a link',
    'javascript:alert(1)',
  ])('rejects %s', (input) => {
    expect(invitationPath(input, origin)).toBeNull();
  });
});
