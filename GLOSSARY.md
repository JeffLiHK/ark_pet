# ArkPet

ArkPet is a Windows desktop pet application featuring Arknights characters, offline voice/animation playback, desktop activities, and a Meta narrative layer.

## Language

### 桌面活動與配置

**散步（Roaming）**
小人在自由模式下自行決定走動方向、距離和休息時間。

**目標行走（Goal walk）**
小人為追逐、前往家具或其他活動走向指定位置。暫停時保留目的地，取消時結束這次行走並通知發起者。

**跑道容量（Lane capacity）**
選定螢幕的工作區依小人高度可容納的跑道數。開跑還需要扣除兩側邊距後至少 100 DIP 的行走距離。

**桌面配置（Desktop configuration）**
可命名、保存及分享的一組小人和各自的造型、位置與活動設定。

**槽位（Slot）**
同一配置內用來區分小人的編號，從 0 起算。槽位 0 是主要小人，畫面上的小人編號從 1 起算。

### Meta Layer (PRTS)

**PRTS 終端（PRTS Terminal）**:
普瑞賽斯與使用者進行 Meta 對話的獨立系統浮層與介面，不佔用一般桌寵小人名額。
_Avoid_: 普瑞賽斯小人、Meta 氣泡、聊天視窗

**干預事件（Intrusion Event）**:
由時間、桌面角色狀態或系統通知觸發，主動喚起 **PRTS 終端** 或在既有通知中插入覆寫備註的 Meta 事件。
_Avoid_: 隨機彈窗、系統通知、小人活動氣泡

**連線紀錄（Connection Memory）**:
保存於本機的 **PRTS 終端** 互動進度，包含已解鎖對話節點、關鍵選擇、對話次數與首次接觸日期。
_Avoid_: 存檔、陪伴紀錄、好感度

**預言家／博士（Oracle / Doctor）**:
**PRTS 終端** 劇本中對使用者的稱呼，依對話階段與 **連線紀錄** 在兩者之間切換。
_Avoid_: 玩家、使用者
