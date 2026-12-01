sealed class LobbyState : ClientState
{
    public override bool HandleCommand(ClientSession session, RoomManager rooms, string text)
    {
        if (text == "ROOM_LIST")
        {
            rooms.SendRoomList(session);
            return true;
        }
        if (text == "RANKING")   // 2:2 AI 대전 최고 연승 상위 10명
        {
            rooms.SendRanking(session);
            return true;
        }

        if (!int.TryParse(text, out int command))
        {
            session.QueueMessage("ERROR 숫자 명령을 입력하세요.");
            return true;
        }

        if (command == 1)
            rooms.CreateRoom(session);
        else if (command == 2)
            rooms.CreateRoom(session, RoomMode.DoubleAi);   // 2:2 AI 방
        else if (command == 3)
            return false;
        else if (command >= 1000)
            rooms.JoinRoom(session, command);
        else
            session.QueueMessage("ERROR 잘못된 명령입니다.");

        return true;
    }
}
