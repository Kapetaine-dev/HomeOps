using HomeOps.Pm1Simulator;

// Lab (spec §17) : la prise sur le port 80 du réseau des cibles, le pilotage des scénarios sur le port 8081, publié sur la
// seule boucle locale de l'hôte pour deploy/lab-check.sh.
var app = Pm1Simulator.Create(new Pm1Device(), "http://+:80", "http://+:8081", control: 8081);
app.Run();
