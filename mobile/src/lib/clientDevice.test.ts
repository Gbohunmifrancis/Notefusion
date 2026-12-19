import { test } from 'node:test';
import assert from 'node:assert/strict';
import { clientDeviceHeader, sendsClientDevice } from './clientDevice.ts';

test('the phone as the server parses it', () => {
  assert.equal(
    clientDeviceHeader({ app: '1.9.2 (412)', os: 'Android', osVersion: '14', maker: 'Google', model: 'Pixel 8' }),
    'app=1.9.2 (412); os=Android; osVersion=14; maker=Google; model=Pixel 8',
  );
});

test('null parts are left out and separators cleaned', () => {
  assert.equal(clientDeviceHeader({ app: null, os: 'Android', model: 'A;B=C' }), 'os=Android; model=A B C');
});

test('only auth and admin paths', () => {
  assert.equal(sendsClientDevice('/api/auth/login'), true);
  assert.equal(sendsClientDevice('/api/admin/users'), true);
  assert.equal(sendsClientDevice('/api/library'), false);
});

test('non-ASCII is dropped and an all non-ASCII value left out; no os leaves os out', () => {
  assert.equal(clientDeviceHeader({ os: 'Android', model: 'Ксиоми 13' }), 'os=Android; model=13');
  assert.equal(clientDeviceHeader({ os: 'Android', model: 'Ксиоми' }), 'os=Android');
  assert.equal(clientDeviceHeader({ os: null, model: 'Pixel' }), 'model=Pixel');
});
