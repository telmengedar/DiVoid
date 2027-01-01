/** The steps of a free change exactly as the backend writes them into `text`. */
export const CHANGE_STEPS = String.raw`[{"Form":"call","Method":"PATCH","Path":"/v1/feedsources/148","Body":"[{\"op\":\"replace\",\"path\":\"/companyId\",\"value\":615}]","Conditions":[{"Path":"/v1/feedsources/148","Field":["companyId"],"Expect":"empty","OldValue":true},{"Path":"/v1/feedsources/149","Field":["name"],"Expect":"value","Value":"\"Fraö\\nx\"","OldValue":false},{"Path":"/v1/feedsources/149","Field":["gone"],"Expect":"missing","OldValue":false},{"Path":"/v1/feedsources/149","Field":[],"Expect":"count","Value":"0","OldValue":false}],"KeepsWorking":true,"Notes":[]},{"Form":"call","Method":"PATCH","Path":"/v1/wallets/7","Body":"[{\"op\":\"replace\",\"path\":\"/monthlybudget\",\"value\":250.50}]","Conditions":[{"Path":"/v1/wallets/7","Field":["monthlybudget"],"Expect":"value","Value":"100.0","OldValue":true}],"KeepsWorking":false,"Notes":["Switching autorefill on cannot be undone"]},{"Form":"change","Method":"PUT","Path":"/v1/feeds/specifications/11","Field":["jobStructure","salary"],"New":"{\"min\":5.0,\"big\":123456789012345678901234567890,\"f\":0.10,\"s\":\"a\\nb\"}","KeepsWorking":true,"Notes":[]},{"Form":"change","Method":"PUT","Path":"/v1/feeds/specifications/12","Field":["title"],"Old":"null","New":"\"x\"","KeepsWorking":true,"Notes":[]},{"Form":"call","Method":"POST","Path":"/v1/tickets","Title":"jobpool.evaluate","Body":"{\"topic\":\"jobpool.evaluate\",\"data\":\"{\\\"a\\\":1}\",\"e\":1e3,\"n\":null,\"t\":true,\"l\":[],\"o\":{},\"q\":\"<>&'+\\\"\\\\\"}","Conditions":[],"KeepsWorking":false,"Notes":[]},{"Form":"call","Method":"DELETE","Path":"/v1/items/1","Conditions":[],"KeepsWorking":false,"Notes":[]}]`;

/** The declaration of that free change exactly as the backend writes it. */
export const CHANGE_DECLARATION = String.raw`{"Parameters":[{"Name":"free change","Repository":false}],"TimeLimitSeconds":0,"GithubToken":false,"Kind":"http","Target":{"Name":"mamgo","Description":"mamgo production","Address":"https://api.mamgo.io","User":"divoid","Paths":[{"Method":"GET","Path":"/v1/feedsources/*","ChangeField":false,"KeepsWorking":false},{"Method":"GET","Path":"/v1/feeds/specifications/*","ChangeField":false,"KeepsWorking":false},{"Method":"GET","Path":"/v1/wallets/*","ChangeField":false,"KeepsWorking":false},{"Method":"PATCH","Path":"/v1/feedsources/*","ChangeField":false,"KeepsWorking":true},{"Method":"PUT","Path":"/v1/feeds/specifications/*","ChangeField":true,"KeepsWorking":true},{"Method":"PATCH","Path":"/v1/wallets/*","ChangeField":false,"KeepsWorking":false,"Note":"Switching autorefill on cannot be undone","PatchPaths":["/monthlybudget","/autorefill"]},{"Method":"POST","Path":"/v1/tickets","ChangeField":false,"KeepsWorking":false,"ValueField":"topic","Values":["jobpool.evaluate"]},{"Method":"DELETE","Path":"/v1/items/*","ChangeField":false,"KeepsWorking":false}]}}`;

/** The declaration of the known script `promote`, as shipped. */
export const PROMOTE_DECLARATION = String.raw`{
  "parameters": [
    { "name": "repository", "repository": true },
    { "name": "commit", "pattern": "[0-9a-f]{40}" },
    { "name": "target", "pattern": "master|main" }
  ],
  "githubToken": true,
  "link": "https://github.com/{repository}/compare/{target}...{commit}"
}
`;

/** The declaration of a reading query as the backend writes it, without the members which are null. */
export const QUERY_DECLARATION = String.raw`{"Parameters":[{"Name":"free change","Repository":false}],"TimeLimitSeconds":60,"MaximumRows":200,"MaximumBytes":32768,"GithubToken":false,"Kind":"postgres","Target":{"Name":"mamgo-reading","Description":"mamgo production","User":"divoid_read","Host":"db.example.test","Port":5432,"Database":"mamgo","Rights":"read"}}`;

/** The declaration of the known script `workflow`, as shipped. */
export const WORKFLOW_DECLARATION = String.raw`{
  "parameters": [
    { "name": "repository", "repository": true },
    { "name": "target", "pattern": "dev|workflow/[A-Za-z0-9][A-Za-z0-9_-]{0,60}" },
    { "name": "files", "workflowFiles": true }
  ],
  "githubToken": true,
  "githubWorkflows": "required"
}
`;

/** The declaration of a changing query as the backend writes it, without the members which are null. */
export const UPDATE_DECLARATION = String.raw`{"Parameters":[{"Name":"free change","Repository":false}],"TimeLimitSeconds":60,"MaximumRows":0,"MaximumBytes":0,"GithubToken":false,"Kind":"postgres","Target":{"Name":"mamgo-changing","Description":"mamgo production","User":"divoid_change","Host":"db.example.test","Port":5432,"Database":"mamgo","Rights":"change"},"Change":{"Kind":"update","Table":"public.item","Rows":85}}`;
