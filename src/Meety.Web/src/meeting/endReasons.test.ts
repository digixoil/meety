import { ConnectionError, DisconnectReason } from 'livekit-client';
import { connectFailure, disconnectReason } from './endReasons';

describe('end reasons', () => {
  it('maps disconnect reasons; anything unknown is a lost connection', () => {
    expect(disconnectReason(DisconnectReason.CLIENT_INITIATED)).toBe('left');
    expect(disconnectReason(DisconnectReason.ROOM_DELETED)).toBe('ended');
    expect(disconnectReason(DisconnectReason.ROOM_CLOSED)).toBe('ended');
    expect(disconnectReason(DisconnectReason.PARTICIPANT_REMOVED)).toBe('removed');
    expect(disconnectReason(DisconnectReason.DUPLICATE_IDENTITY)).toBe('duplicate');
    expect(disconnectReason(DisconnectReason.JOIN_FAILURE)).toBe('failed');
    expect(disconnectReason(undefined)).toBe('connection-lost');
  });

  it('tells a full or ended meeting from other connection failures', () => {
    expect(connectFailure(new Error('room is full'))).toBe('full');
    expect(connectFailure(new Error('max participants reached'))).toBe('full');
    expect(connectFailure(new Error('requested room does not exist'))).toBe('ended');
    expect(connectFailure(ConnectionError.notAllowed('not found', 404))).toBe('ended');
    expect(connectFailure(new Error('timeout'))).toBe('failed');
    expect(connectFailure('nothing')).toBe('failed');
  });
});
