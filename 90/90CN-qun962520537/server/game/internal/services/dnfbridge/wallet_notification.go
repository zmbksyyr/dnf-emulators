package dnfbridge

// queueWalletUpdateForOnlineRecipient pushes the authoritative account wallet
// (cera / token cera / happy token cera) to one online character as class0/0x0035.
//
// Wallet ownership is committed by the GM process; this is a best-effort
// projection that only refreshes the client display. Offline recipients receive
// the same projection when they next select a character (see
// sendCurrentAccountWallet callers), so a false/online=false result is not an error.
func (s *Service) queueWalletUpdateForOnlineRecipient(characterID uint16) (bool, error) {
	identity, online := s.onlineGameSessionCharacterSnapshot(characterID)
	if !online {
		return false, nil
	}
	err := s.tryPostGameSessionCharacterEvent(identity.session, "wallet-update", identity.character, identity.generation, func() error {
		if !s.boundGameSessionCharacterCurrent(identity) {
			return nil
		}
		return s.sendCurrentAccountWallet(identity.session)
	})
	return true, err
}
