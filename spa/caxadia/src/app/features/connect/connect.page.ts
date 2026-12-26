import { Component } from '@angular/core';
import { ConnectPage as SharedConnectPage } from '@jagveerllc/platform/shell';

@Component({
  selector: 'app-connect-assistant-page',
  imports: [SharedConnectPage],
  template: `
    <app-connect-page
      subtitle="Catch up on conversations and prepare posts with your assistant."
      access="Your assistant can read your network and private posts in the chosen workspace."
      permissions="You can also allow reading and creating unpublished article drafts. Allowing posts and replies lets it publish as the selected profile without another review. Leave this off to keep control of publishing."
      example="What’s everyone talking about on Caxadia today? Link me to the original posts."
    />
  `,
})
export class ConnectPage {}
